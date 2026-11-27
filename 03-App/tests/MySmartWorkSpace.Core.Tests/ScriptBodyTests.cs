using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.Core.Tests;

public sealed class ScriptBodyTests
{
    [Theory]
    [InlineData("async (args) => { return 1; }")]
    [InlineData("  async (args) => { return 1; };  ")]
    [InlineData("(a) => a.x")]
    [InlineData("args => 1")]
    [InlineData("async () => 1")]
    [InlineData("async function (args) { return 1; }")]
    public void FunctionExpressions_AreCalled(string script)
    {
        var body = ScriptSkillHost.NormalizeBody(script);

        Assert.StartsWith("return await (", body);
        Assert.EndsWith(")(args);", body);
    }

    [Theory]
    [InlineData("return document.title;")]
    [InlineData("const x = (a) => a; return x(1);")]
    [InlineData("argsCopy = 1; return argsCopy;")]
    public void Bodies_StayUnchanged(string script) =>
        Assert.Equal(script, ScriptSkillHost.NormalizeBody(script));
}
