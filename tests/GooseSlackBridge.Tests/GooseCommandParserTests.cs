using GooseSlackBridge.Models;
using GooseSlackBridge.Parsing;
using Xunit;

namespace GooseSlackBridge.Tests;

public sealed class GooseCommandParserTests
{
    [Theory]
    [InlineData("help", GooseCommandType.Help)]
    [InlineData("status", GooseCommandType.Status)]
    [InlineData("sessions", GooseCommandType.SessionList)]
    [InlineData("recipe list", GooseCommandType.RecipeList)]
    [InlineData("schedule list", GooseCommandType.ScheduleList)]
    [InlineData("model", GooseCommandType.ModelStatus)]
    [InlineData("model current", GooseCommandType.ModelStatus)]
    [InlineData("model list", GooseCommandType.ModelStatus)]
    [InlineData("model search coder", GooseCommandType.ModelSearch)]
    [InlineData("model set org/model:Q4_K_M", GooseCommandType.ModelSet)]
    [InlineData("model replace old-model org/model:Q4_K_M", GooseCommandType.ModelReplace)]
    [InlineData("model delete old-model", GooseCommandType.ModelDelete)]
    [InlineData("cancel run-1", GooseCommandType.Cancel)]
    [InlineData("mode smart_approve", GooseCommandType.SetMode)]
    [InlineData("schedule run daily", GooseCommandType.ScheduleRunNow)]
    [InlineData("schedule remove daily", GooseCommandType.ScheduleRemove)]
    [InlineData("schedule add daily \"*/5 * * * *\" morning", GooseCommandType.ScheduleAdd)]
    [InlineData("recipe run review path=src/LUNA note=\"include tests\"", GooseCommandType.RecipeRun)]
    public void ParseRecognizesSupportedCommands(string input, GooseCommandType expected)
    {
        var result = GooseCommandParser.Parse(input);

        Assert.Equal(expected, result.Command);
    }

    [Fact]
    public void ParseSchedulePreservesQuotedCronExpression()
    {
        var result = GooseCommandParser.Parse("schedule add hourly \"0 */2 * * *\" backup");

        Assert.Equal(GooseCommandType.ScheduleAdd, result.Command);
        Assert.Equal("hourly", result.ScheduleId);
        Assert.Equal("0 */2 * * *", result.CronExpression);
        Assert.Equal("backup", result.RecipeName);
    }

    [Fact]
    public void ParseRunSupportsCombinedFlagsAndQuotedPrompt()
    {
        var result = GooseCommandParser.Parse(
            "-r project-session --dir \"/home/pi/my project\" --ext developer,git --provider local --model qwen --no-session \"summarize this repository\"");

        Assert.Equal(GooseCommandType.RunPrompt, result.Command);
        Assert.Equal("project-session", result.SessionName);
        Assert.True(result.Resume);
        Assert.True(result.NoSession);
        Assert.Equal("/home/pi/my project", result.WorkingDirectory);
        Assert.Equal("developer,git", result.BuiltinExtensions);
        Assert.Equal("local", result.ProviderOverride);
        Assert.Equal("qwen", result.ModelOverride);
        Assert.Equal("summarize this repository", result.Prompt);
    }

    [Fact]
    public void ParseResumeFlagCanResumeCurrentSession()
    {
        var result = GooseCommandParser.Parse("--resume summarize the build");

        Assert.True(result.Resume);
        Assert.Null(result.SessionName);
        Assert.Equal("summarize the build", result.Prompt);
    }

    [Fact]
    public void ParseModelReplaceAndDeleteRetainArguments()
    {
        var replacement = GooseCommandParser.Parse("model replace old-repo/old-model new-repo/new-model:Q4_K_M");
        var deletion = GooseCommandParser.Parse("model delete repo/model:Q4_K_M");

        Assert.Equal("old-repo/old-model", replacement.OldModel);
        Assert.Equal("new-repo/new-model:Q4_K_M", replacement.ModelOverride);
        Assert.Equal("repo/model:Q4_K_M", deletion.ModelOverride);
    }

    [Fact]
    public void ParseModelProviderAndModelOverride()
    {
        var result = GooseCommandParser.Parse("model anthropic claude-sonnet");

        Assert.Equal(GooseCommandType.SetModelOverride, result.Command);
        Assert.Equal("anthropic", result.ProviderOverride);
        Assert.Equal("claude-sonnet", result.ModelOverride);
    }

    [Fact]
    public void ParseUnquotedPromptWithApostrophe()
    {
        var result = GooseCommandParser.Parse("What's wrong with this code?");

        Assert.Equal(GooseCommandType.RunPrompt, result.Command);
        Assert.Equal("What's wrong with this code?", result.Prompt);
    }

    [Fact]
    public void ParseSingleQuotedRecipeParameter()
    {
        var result = GooseCommandParser.Parse("recipe run review note='include all tests'");

        Assert.Equal("include all tests", result.RecipeParams!["note"]);
    }

    [Fact]
    public void ParseQuotedWindowsPathWithoutDroppingBackslashes()
    {
        var result = GooseCommandParser.Parse("--dir \"C:\\repo\\source\" inspect this");

        Assert.Equal("C:\\repo\\source", result.WorkingDirectory);
        Assert.Equal("inspect this", result.Prompt);
    }
}
