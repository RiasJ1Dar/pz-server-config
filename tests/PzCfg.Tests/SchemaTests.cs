using PzCfg.Core;

namespace PzCfg.Tests;

public class SchemaTests
{
    private readonly Schema _s = Schema.LoadBundled();

    [Fact]
    public void BundledSchemaHasAllOptions()
    {
        Assert.Equal("42.23.0", _s.GameVersion);
        Assert.Equal(145, _s.Server.Count);
        Assert.Equal(269, _s.Sandbox.Count);
    }

    [Theory]
    [InlineData("MaxPlayers", "32", true, "32")]
    [InlineData("MaxPlayers", "0", false, null)]
    [InlineData("MaxPlayers", "abc", false, null)]
    [InlineData("PVP", "1", true, "true")]
    [InlineData("PVP", "FALSE", true, "false")]
    [InlineData("PVP", "yes", false, null)]
    [InlineData("VoiceMaxDistance", "100,5", true, "100.5")]
    [InlineData("VoiceMaxDistance", "100", true, "100.0")]
    [InlineData("PublicName", "My server", true, "My server")]
    public void ValidatesServerValues(string key, string input, bool ok, string? normalized)
    {
        var def = _s.Find(OptionKind.Server, key)!;
        var err = Values.Validate(def, input, out var norm);
        Assert.Equal(ok, err is null);
        if (ok) Assert.Equal(normalized, norm);
    }

    [Fact]
    public void EnumRangeComesFromCount()
    {
        var def = _s.Find(OptionKind.Sandbox, "ZombieLore.Speed")!;
        Assert.Null(Values.Validate(def, "4", out _));
        Assert.NotNull(Values.Validate(def, "5", out _));
        Assert.NotNull(Values.Validate(def, "0", out _));
    }

    [Fact]
    public void EveryServerOptionHasNamesInBothLanguages()
    {
        foreach (var lang in AppTexts.Languages)
        {
            var t = AppTexts.Load(lang);
            var missing = _s.Server.Where(o => t.Get("names", o.Key) is null).Select(o => o.Key).ToList();
            Assert.Empty(missing);
        }
    }
}

public class TextsTests
{
    [Fact]
    public void ErrorCodesAreTranslated()
    {
        var uk = AppTexts.Load("uk");
        Assert.Equal("Число має бути від 1 до 254", uk.Error(new ValueError("err.range", "1", "254")));
        var en = AppTexts.Load("en");
        Assert.Equal("Must be true or false", en.Error(new ValueError("err.boolean")));
    }
}
