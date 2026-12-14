using PzCfg.Core;

namespace PzCfg.Tests;

public class IniTests
{
    private const string Sample = "# comment\r\nPVP=true\r\n\r\n# Port\r\nDefaultPort=16261\r\nUnknownKey=keep me\r\n";

    [Fact]
    public void RoundTripWithoutChangesIsExact()
    {
        var doc = IniDocument.Parse(Sample);
        Assert.Equal(Sample, doc.ToText());
    }

    [Fact]
    public void SetReplacesOnlyThatLine()
    {
        var doc = IniDocument.Parse(Sample);
        doc.Set("PVP", "false");
        Assert.Equal(Sample.Replace("PVP=true", "PVP=false"), doc.ToText());
        Assert.Equal("keep me", doc.Get("UnknownKey"));
    }

    [Fact]
    public void MissingKeyIsAppendedBeforeTrailingBlankLines()
    {
        var doc = IniDocument.Parse("A=1\n\n");
        doc.Set("B", "2");
        Assert.Equal("A=1\nB=2\n\n", doc.ToText());
    }

    [Fact]
    public void ValueIsTakenAfterFirstEqualsAndLineIsTrimmed()
    {
        var doc = IniDocument.Parse("  Seed=a=b  \n");
        Assert.Equal("a=b", doc.Get("Seed"));
    }

    [Fact]
    public void BomIsKept()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. "A=1\n"u8.ToArray()];
        var doc = IniDocument.FromBytes(bytes);
        doc.Set("A", "2");
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "A=2\n"u8.ToArray()], doc.ToBytes());
    }

    [Fact]
    public void LineBreakInValueIsRefused()
    {
        var doc = IniDocument.Parse("");
        Assert.Throws<ArgumentException>(() => doc.Set("A", "x\ny"));
    }
}
