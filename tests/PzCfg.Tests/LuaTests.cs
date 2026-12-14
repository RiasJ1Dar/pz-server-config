using PzCfg.Core;

namespace PzCfg.Tests;

public class LuaTests
{
    private const string Sample =
        "SandboxVars = {\r\n" +
        "    VERSION = 6,\r\n" +
        "    -- Населення. 1 = Божевільне\r\n" +
        "    Zombies = 4,\r\n" +
        "    StartYear = 1,\r\n" +
        "    Name = \"a \\\"b\\\" c\",\r\n" +
        "    Neg = -1.5,\r\n" +
        "    ZombieLore = {\r\n" +
        "        -- швидкість\r\n" +
        "        Speed = 2,\r\n" +
        "        Active = true,\r\n" +
        "    },\r\n" +
        "}\r\n";

    [Fact]
    public void ReadsValues()
    {
        var d = LuaDocument.Parse(Sample);
        Assert.Equal("4", d.Get("Zombies"));
        Assert.Equal("2", d.Get("ZombieLore.Speed"));
        Assert.Equal("true", d.Get("ZombieLore.Active"));
        Assert.Equal("a \"b\" c", d.Get("Name"));
        Assert.Equal("-1.5", d.Get("Neg"));
    }

    [Fact]
    public void ReplacesOnlyTheValue()
    {
        var d = LuaDocument.Parse(Sample);
        d.SetLiteral("ZombieLore.Speed", "3");
        Assert.Equal(Sample.Replace("Speed = 2", "Speed = 3"), d.Text);
    }

    [Fact]
    public void WritesEscapedStrings()
    {
        var d = LuaDocument.Parse(Sample);
        d.SetLiteral("Name", LuaDocument.Literal(OptionType.String, "x\\y\"z\nw"));
        Assert.Equal("x\\y\"z\nw", d.Get("Name"));
        Assert.Contains("Name = \"x\\\\y\\\"z\\nw\",", d.Text);
    }

    [Fact]
    public void AddsMissingKeyToExistingTable()
    {
        var d = LuaDocument.Parse(Sample);
        d.SetLiteral("ZombieLore.Memory", "2");
        Assert.Equal("2", d.Get("ZombieLore.Memory"));
        Assert.Contains("        Active = true,\r\n        Memory = 2,\r\n    },", d.Text);
    }

    [Fact]
    public void AddsMissingTable()
    {
        var d = LuaDocument.Parse(Sample);
        d.SetLiteral("Basement.SpawnFrequency", "4");
        Assert.Equal("4", d.Get("Basement.SpawnFrequency"));
        Assert.Equal("6", d.Get("VERSION"));
        Assert.Equal("2", d.Get("ZombieLore.Speed"));
    }

    [Fact]
    public void AddsSeparatorWhenLastFieldHasNone()
    {
        var d = LuaDocument.Parse("SandboxVars = {\n    A = 1\n}\n");
        d.SetLiteral("B", "2");
        Assert.Equal("SandboxVars = {\n    A = 1,\n    B = 2,\n}\n", d.Text);
    }

    [Fact]
    public void SkipsLongComments()
    {
        var d = LuaDocument.Parse("--[[ head\n}]]\nSandboxVars = { --[==[ x ]==] A = [[long\nstring]], B = 0x10 }");
        Assert.Equal("long\nstring", d.Get("A"));
        Assert.Equal("0x10", d.Get("B"));
    }

    [Theory]
    [InlineData("SandboxVars = { A = 1 ")]
    [InlineData("SandboxVars = { A = }")]
    [InlineData("SandboxVars = { A = \"x }")]
    [InlineData("SandboxVars = { A = 1 B = 2 }")]
    public void RejectsBrokenFiles(string text)
    {
        Assert.Throws<FormatException>(() => LuaDocument.Parse(text));
    }
}
