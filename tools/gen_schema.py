"""Generate schema/<version>.json: the list of server (.ini) and sandbox options.

Inputs (all local, nothing is downloaded):
  1. A folder with decompiled game sources (Vineflower or similar) that holds
     zombie/network/ServerOptions.java and zombie/SandboxOptions.java.
     The decompiled sources are only read; they are never copied into this repo.
  2. The game folder (for media/lua/client/OptionScreens/ServerSettingsScreen.lua,
     which gives the groups and pages the game shows).
  3. javap from any JDK, to count the values of the two Java enums the
     sandbox uses (InjurySeverity, DamageModifier).

The schema holds only facts (names, types, ranges, defaults, groups).
Translated names and descriptions are read from the game at run time.

Usage:
  python gen_schema.py <decompiled-dir> <game-dir> <javap> <version> <out.json>
"""
import glob
import json
import re
import subprocess
import sys


def find(src, name):
    hits = glob.glob(src + '/**/' + name, recursive=True)
    if not hits:
        sys.exit(f'{name} not found under {src}')
    return hits[0]


def flat(path):
    with open(path, encoding='utf-8') as f:
        return re.sub(r'\s+', ' ', f.read())


def split_args(text):
    return [x.strip() for x in re.findall(r'\s*"(?:[^"\\]|\\.)*"\s*|[^,]+', text) if x.strip()]


def unquote(s):
    body = s[1:-1]
    return re.sub(r'\\(.)', lambda m: {'n': '\n', 'r': '\r', 't': '\t'}.get(m.group(1), m.group(1)), body)


def num(s):
    s = s.strip()
    if s in ('Integer.MAX_VALUE', '2147483647'):
        return 2147483647
    if s in ('Integer.MIN_VALUE',):
        return -2147483648
    s = re.sub(r'[FfDd]$', '', s)
    try:
        v = float(s)
    except ValueError:
        return None  # computed at run time (random seed, etc.)
    return int(v) if v.is_integer() and 'E' not in s.upper() and '.' not in s else v


def enum_count(javap, game_dir, cls):
    out = subprocess.run([javap, '-cp', game_dir + '/projectzomboid.jar', cls],
                         capture_output=True, text=True, check=True).stdout
    return len(re.findall(r'public static final ' + re.escape(cls) + r' \w+;', out))


def enum_default_index(javap, game_dir, cls, const):
    out = subprocess.run([javap, '-cp', game_dir + '/projectzomboid.jar', cls],
                         capture_output=True, text=True, check=True).stdout
    names = re.findall(r'public static final ' + re.escape(cls) + r' (\w+);', out)
    return names.index(const) + 1


def server_options(src):
    text = flat(find(src, 'ServerOptions.java'))
    res = []
    for m in re.finditer(r'new ServerOptions\.(\w+)ServerOption\(\s*this,\s*"([^"]+)",(.*?)\);', text):
        t, name, a = m.groups()
        args = split_args(a)
        d = {'key': name, 'type': t.lower()}
        if t in ('Integer', 'Double'):
            d.update(min=num(args[0]), max=num(args[1]), default=num(args[2]))
            if t == 'Double':
                d.update(min=float(d['min']), max=float(d['max']),
                         default=None if d['default'] is None else float(d['default']))
        elif t == 'Boolean':
            d['default'] = args[0] == 'true'
        elif t == 'Enum':
            d.update(type='enum', count=int(args[0]), default=int(args[1]))
        else:  # String, Text
            dv = args[0]
            d['default'] = unquote(dv) if dv.startswith('"') else None
            if len(args) > 1 and re.fullmatch(r'-?\d+', args[1]):
                d['maxLength'] = int(args[1])
        if 'Rand.Next' in a or 'GameServer.seed' in a:
            d['default'] = None
            d['generated'] = True
        res.append(d)
    return res


def sandbox_options(src, game_dir, javap):
    text = flat(find(src, 'SandboxOptions.java'))
    imports = dict(re.findall(r'import ([\w.]+\.(\w+));', open(find(src, 'SandboxOptions.java'), encoding='utf-8').read()))
    imports = {short: full for full, short in imports.items()}
    res = []
    pat = r'= (?:SandboxOptions\.this\.|this\.)?new(Boolean|Double|Enum|Integer|String)Option\(\s*"([^"]+)",?(.*?)\)((?:\s*\.\w+\("[^"]*"\))*);'
    for m in re.finditer(pat, text):
        t, name, a, chain = m.groups()
        args = split_args(a)
        trm = re.search(r'setTranslation\("([^"]+)"\)', chain or '')
        d = {'key': name, 'type': t.lower(), 'tr': trm.group(1) if trm else name.split('.')[-1]}
        if t in ('Integer', 'Double'):
            d.update(min=num(args[0]), max=num(args[1]), default=num(args[2]))
            if t == 'Double':
                d.update(min=float(d['min']), max=float(d['max']), default=float(d['default']))
        elif t == 'Boolean':
            d['default'] = args[0] == 'true'
        elif t == 'Enum':
            if args[0].endswith('.class'):
                cls = imports[args[0][:-6]]
                d.update(count=enum_count(javap, game_dir, cls),
                         default=enum_default_index(javap, game_dir, cls, args[1].split('.')[-1]))
            elif name == 'DayLength':
                # Servers (dedicated and Host) allow 30 values, see newEnumOption("DayLength", ... ? 27 : 30, 4).
                d.update(count=30, default=int(args[1]))
            else:
                d.update(count=int(args[0]), default=int(args[1]))
        else:
            d['default'] = unquote(args[0]) if args else ''
        res.append(d)
    return res


def settings_table(game_dir):
    path = game_dir + '/media/lua/client/OptionScreens/ServerSettingsScreen.lua'
    with open(path, encoding='utf-8') as f:
        lua = f.read()
    start = lua.index('SettingsTable = {')
    body = lua[start:lua.index('\nlocal serverOptions', start)]
    pages = {'INI': [], 'Sandbox': []}
    where = {}
    cat = None
    page = None
    for line in body.splitlines():
        s = line.strip()
        mc = re.match(r'name = "(INI|Sandbox)",', s)
        if mc:
            cat = mc.group(1)
            continue
        mp = re.match(r'name = "([A-Za-z]+)",?$', s)
        if mp:
            page = {'id': mp.group(1)}
            pages[cat].append(page)
            continue
        if page is not None and 'customui' in s:
            page['custom'] = True
        if page is not None and 'steamOnly = true' in s:
            page['steamOnly'] = True
        for ms in re.finditer(r'\{ name = "([^"]+)"', s):
            where.setdefault((cat, ms.group(1)), page['id'])
    return pages, where


def main():
    src, game_dir, javap, version, out = sys.argv[1:6]
    srv = server_options(src)
    sand = sandbox_options(src, game_dir, javap)
    pages, where = settings_table(game_dir)
    for d in srv:
        d['group'] = where.get(('INI', d['key']))
    for d in sand:
        d['page'] = where.get(('Sandbox', d['key']))
    schema = {
        'gameVersion': version,
        'sandboxFileVersion': 6,
        'serverGroups': pages['INI'],
        'sandboxPages': pages['Sandbox'],
        'server': srv,
        'sandbox': sand,
    }
    with open(out, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(schema, f, ensure_ascii=False, indent=1)
        f.write('\n')
    print(f'server {len(srv)}, sandbox {len(sand)}, '
          f'server without group {sum(1 for d in srv if not d["group"])}, '
          f'sandbox without page {sum(1 for d in sand if not d["page"])}')


if __name__ == '__main__':
    main()
