namespace GooseSlackBridge.Models;

public enum GooseCommandType
{
    RunPrompt,
    RecipeList,
    RecipeRun,
    ScheduleList,
    ScheduleAdd,
    ScheduleRunNow,
    ScheduleRemove,
    SessionList,
    SetMode,
    SetModelOverride,
    ModelStatus,
    ModelSearch,
    ModelSet,
    ModelReplace,
    ModelDelete,
    Cancel,
    Status,
    Help
}

public sealed record GooseRequest(
    GooseCommandType Command,
    string? Prompt = null,
    string? SessionName = null,
    bool Resume = false,
    bool NoSession = false,
    string? WorkingDirectory = null,
    string? RecipeName = null,
    Dictionary<string, string>? RecipeParams = null,
    string? ScheduleId = null,
    string? CronExpression = null,
    string? ModeOverride = null,
    string? ProviderOverride = null,
    string? ModelOverride = null,
    string? OldModel = null,
    string? BuiltinExtensions = null);
