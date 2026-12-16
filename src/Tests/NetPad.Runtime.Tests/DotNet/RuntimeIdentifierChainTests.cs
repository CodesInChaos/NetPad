using System.Runtime.InteropServices;
using NetPad.DotNet;

namespace NetPad.Runtime.Tests.DotNet;

public class RuntimeIdentifierChainTests
{
    [Fact]
    public void Current_StartsWithThisPlatform_AndEndsWithAny()
    {
        var chain = RuntimeIdentifierChain.Current;

        Assert.Equal(RuntimeInformation.RuntimeIdentifier, chain[0]);
        Assert.Contains("any", chain);
    }

    [Theory]
    [InlineData("linux-x64", true, new[] { "linux-x64", "linux", "unix-x64", "unix", "any", "base" })]
    [InlineData("osx-arm64", false, new[] { "osx-arm64", "osx", "unix-arm64", "unix", "any", "base" })]
    [InlineData("win-x64", false, new[] { "win-x64", "win", "any", "base" })]
    [InlineData(
        "linux-musl-x64",
        true,
        new[] { "linux-musl-x64", "linux-musl", "linux-x64", "linux", "unix-x64", "unix", "any", "base" })]
    // A .NET that a Linux distribution builds itself
    [InlineData(
        "ubuntu.24.04-x64",
        true,
        new[] { "ubuntu.24.04-x64", "ubuntu.24.04", "linux-x64", "linux", "unix-x64", "unix", "any", "base" })]
    [InlineData("oddity", false, new[] { "oddity", "any", "base" })]
    public void Guess_GoesFromMostToLeastSpecific(string runtimeIdentifier, bool isLinux, string[] expected)
    {
        Assert.Equal(expected, RuntimeIdentifierChain.Guess(runtimeIdentifier, isLinux));
    }
}
