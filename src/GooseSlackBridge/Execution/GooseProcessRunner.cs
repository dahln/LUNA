using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GooseSlackBridge.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GooseSlackBridge.Execution;

public sealed class GooseProcessRunner(IConfiguration configuration, ILogger<GooseProcessRunner> logger)
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(1500);
    private readonly ConcurrentDictionary<string, Process> _activeProcesses = new(StringComparer.Ordinal);
    private string _currentMode = Environment.GetEnvironmentVariable("GOOSE_MODE") ?? "auto";
    private string? _currentProvider;
    private string? _currentModel;

    public int ActiveProcessCount => _activeProcesses.Count;

    public async Task<string> ExecuteAsync(
        GooseRequest request,
        string sessionKey,
        Func<string, Task>? onProgressUpdate = null,
        CancellationToken cancellationToken = default)
    {
        switch (request.Command)
        {
            case GooseCommandType.Help:
                return HelpText;
            case GooseCommandType.SetMode:
                _currentMode = request.ModeOverride!;
                return $"Goose mode set to `{_currentMode}`.";
            case GooseCommandType.SetModelOverride:
                _currentProvider = request.ProviderOverride;
                _currentModel = request.ModelOverride;
                return $"Model override set to `{_currentProvider}/{_currentModel}` for subsequent runs.";
            case GooseCommandType.Cancel:
                return CancelRun(request.SessionName, sessionKey);
            case GooseCommandType.Status:
                return await GetSystemStatusAsync(sessionKey, cancellationToken);
            case GooseCommandType.ModelStatus:
                return await GetModelStatusAsync(sessionKey, cancellationToken);
            case GooseCommandType.ModelSearch:
                return await RunGooseAsync(
                    sessionKey,
                    ["local-models", "search", request.Prompt!, "-l", "8"],
                    streaming: false,
                    onProgressUpdate,
                    cancellationToken);
            case GooseCommandType.ModelSet:
                return await SetModelAsync(sessionKey, request.ModelOverride!, cancellationToken);
            case GooseCommandType.ModelReplace:
                return await ReplaceModelAsync(sessionKey, request.OldModel!, request.ModelOverride!, cancellationToken);
            case GooseCommandType.ModelDelete:
                return await RunGooseAsync(
                    sessionKey,
                    ["local-models", "delete", request.ModelOverride!],
                    streaming: false,
                    onProgressUpdate,
                    cancellationToken);
            case GooseCommandType.RecipeList:
                return await RunGooseAsync(sessionKey, ["recipe", "list"], false, onProgressUpdate, cancellationToken);
            case GooseCommandType.RecipeRun:
                return await RunRecipeAsync(request, sessionKey, onProgressUpdate, cancellationToken);
            case GooseCommandType.ScheduleList:
                return await RunGooseAsync(sessionKey, ["schedule", "list"], false, onProgressUpdate, cancellationToken);
            case GooseCommandType.ScheduleAdd:
                return await RunGooseAsync(
                    sessionKey,
                    ["schedule", "add", "--schedule-id", request.ScheduleId!, "--cron", request.CronExpression!, "--recipe-source", request.RecipeName!],
                    false,
                    onProgressUpdate,
                    cancellationToken);
            case GooseCommandType.ScheduleRunNow:
                return await RunGooseAsync(
                    sessionKey,
                    ["schedule", "run-now", "--schedule-id", request.ScheduleId!],
                    false,
                    onProgressUpdate,
                    cancellationToken);
            case GooseCommandType.ScheduleRemove:
                return await RunGooseAsync(
                    sessionKey,
                    ["schedule", "remove", "--schedule-id", request.ScheduleId!],
                    false,
                    onProgressUpdate,
                    cancellationToken);
            case GooseCommandType.SessionList:
                return await RunGooseAsync(sessionKey, ["session", "list", "-l", "10"], false, onProgressUpdate, cancellationToken);
            case GooseCommandType.RunPrompt:
                return await RunPromptAsync(request, sessionKey, onProgressUpdate, cancellationToken);
            default:
                return HelpText;
        }
    }

    private async Task<string> RunPromptAsync(
        GooseRequest request,
        string sessionKey,
        Func<string, Task>? onProgressUpdate,
        CancellationToken cancellationToken)
    {
        var args = new List<string> { "run" };
        if (!request.NoSession)
        {
            args.AddRange(["-n", request.SessionName ?? sessionKey]);
            if (request.Resume)
                args.Add("-r");
        }
        else
        {
            args.Add("--no-session");
        }

        args.AddRange(["--output-format", "stream-json"]);
        if (!string.IsNullOrWhiteSpace(request.BuiltinExtensions))
            args.AddRange(["--with-builtin", request.BuiltinExtensions]);
        if (!string.IsNullOrWhiteSpace(request.ProviderOverride))
            args.AddRange(["--provider", request.ProviderOverride]);
        if (!string.IsNullOrWhiteSpace(request.ModelOverride))
            args.AddRange(["--model", request.ModelOverride]);
        args.AddRange(["-t", request.Prompt ?? string.Empty]);

        return await RunGooseAsync(
            sessionKey,
            args,
            streaming: true,
            onProgressUpdate,
            cancellationToken,
            request.WorkingDirectory);
    }

    private async Task<string> RunRecipeAsync(
        GooseRequest request,
        string sessionKey,
        Func<string, Task>? onProgressUpdate,
        CancellationToken cancellationToken)
    {
        var args = new List<string> { "run", "--recipe", request.RecipeName! };
        foreach (var parameter in request.RecipeParams ?? [])
            args.AddRange(["--params", $"{parameter.Key}={parameter.Value}"]);
        args.AddRange(["--output-format", "stream-json"]);
        return await RunGooseAsync(sessionKey, args, true, onProgressUpdate, cancellationToken);
    }

    private async Task<string> SetModelAsync(string sessionKey, string model, CancellationToken cancellationToken)
    {
        var download = await RunGooseAsync(sessionKey, ["local-models", "download", model], false, null, cancellationToken);
        if (!download.StartsWith("Exit code: 0", StringComparison.Ordinal))
            return download;

        await UpdateGooseConfigAsync("GOOSE_PROVIDER", "local", cancellationToken);
        await UpdateGooseConfigAsync("GOOSE_MODEL", model, cancellationToken);
        _currentProvider = "local";
        _currentModel = model;
        return $"{download}\nActive local model set to `{model}`.";
    }

    private async Task<string> ReplaceModelAsync(string sessionKey, string oldModel, string newModel, CancellationToken cancellationToken)
    {
        var download = await RunGooseAsync(sessionKey, ["local-models", "download", newModel], false, null, cancellationToken);
        if (!download.StartsWith("Exit code: 0", StringComparison.Ordinal))
            return $"New model download failed; the active model was not changed.\n{download}";

        await UpdateGooseConfigAsync("GOOSE_PROVIDER", "local", cancellationToken);
        await UpdateGooseConfigAsync("GOOSE_MODEL", newModel, cancellationToken);
        _currentProvider = "local";
        _currentModel = newModel;

        var deletion = await RunGooseAsync(sessionKey, ["local-models", "delete", oldModel], false, null, cancellationToken);
        return $"Active model changed to `{newModel}`.\n{deletion}";
    }

    private async Task<string> GetModelStatusAsync(string sessionKey, CancellationToken cancellationToken)
    {
        var configPath = GetGooseConfigPath();
        var provider = ReadConfigValue(configPath, "GOOSE_PROVIDER") ?? "(not set)";
        var model = ReadConfigValue(configPath, "GOOSE_MODEL") ?? "(not set)";
        var models = await RunGooseAsync(sessionKey, ["local-models", "list"], false, null, cancellationToken);
        return $"Provider: `{provider}`\nModel: `{model}`\n\nLocal models:\n{models}";
    }

    private async Task<string> GetSystemStatusAsync(string sessionKey, CancellationToken cancellationToken)
    {
        var temperature = ReadTemperature();
        var load = await ReadFileOrDefaultAsync("/proc/loadavg", "unavailable", cancellationToken);
        var version = await RunGooseAsync(sessionKey, ["--version"], false, null, cancellationToken);
        return $"Goose: {version}\nCPU temperature: {temperature}\nLoad average: {load.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "unavailable"}\nActive Goose runs: {_activeProcesses.Count}";
    }

    private static string ReadTemperature()
    {
        try
        {
            var raw = File.ReadAllText("/sys/class/thermal/thermal_zone0/temp").Trim();
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var milliCelsius)
                ? $"{milliCelsius / 1000.0:0.0} °C"
                : "unavailable";
        }
        catch (IOException)
        {
            return "unavailable";
        }
        catch (UnauthorizedAccessException)
        {
            return "unavailable";
        }
    }

    private static async Task<string> ReadFileOrDefaultAsync(string path, string fallback, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllTextAsync(path, cancellationToken);
        }
        catch (IOException)
        {
            return fallback;
        }
        catch (UnauthorizedAccessException)
        {
            return fallback;
        }
    }

    private async Task<string> RunGooseAsync(
        string sessionKey,
        IReadOnlyList<string> arguments,
        bool streaming,
        Func<string, Task>? onProgressUpdate,
        CancellationToken cancellationToken,
        string? workingDirectory = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ResolveBinaryPath(),
            WorkingDirectory = ResolveWorkingDirectory(workingDirectory),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        startInfo.Environment["GOOSE_DISABLE_KEYRING"] = "1";
        startInfo.Environment["GOOSE_MODE"] = _currentMode;
        startInfo.Environment["GOOSE_CONTEXT_LIMIT"] = configuration["Goose:ContextLimit"] ?? "8192";
        if (!string.IsNullOrWhiteSpace(_currentProvider))
            startInfo.Environment["GOOSE_PROVIDER"] = _currentProvider;
        if (!string.IsNullOrWhiteSpace(_currentModel))
            startInfo.Environment["GOOSE_MODEL"] = _currentModel;

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            return "Failed to start Goose.";
        if (!_activeProcesses.TryAdd(sessionKey, process))
        {
            process.Kill(entireProcessTree: true);
            return "A Goose process is already active for this session.";
        }

        try
        {
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            var output = streaming
                ? await ReadProgressOutputAsync(process, onProgressUpdate, cancellationToken)
                : await process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var stderr = await stderrTask;
            var result = output.Trim();
            if (!string.IsNullOrWhiteSpace(stderr))
                result = string.IsNullOrWhiteSpace(result) ? stderr.Trim() : $"{result}\n{stderr.Trim()}";
            return $"Exit code: {process.ExitCode}\n{result}".TrimEnd();
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogError(exception, "Goose process failed for session {SessionKey}", sessionKey);
            TryKill(process);
            return $"Goose process failed: {exception.Message}";
        }
        finally
        {
            _activeProcesses.TryRemove(new KeyValuePair<string, Process>(sessionKey, process));
        }
    }

    private async Task<string> ReadProgressOutputAsync(
        Process process,
        Func<string, Task>? onProgressUpdate,
        CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        var lastUpdate = DateTimeOffset.UtcNow;
        while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
        {
            var update = ParseStreamEvent(line);
            if (!string.IsNullOrEmpty(update))
                output.AppendLine(update);
            if (onProgressUpdate is not null &&
                output.Length > 0 &&
                DateTimeOffset.UtcNow - lastUpdate >= ProgressInterval)
            {
                await onProgressUpdate(output.ToString());
                lastUpdate = DateTimeOffset.UtcNow;
            }
        }

        return output.ToString();
    }

    private static string ParseStreamEvent(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var eventType = GetString(root, "type");
            if (eventType != "message")
                return string.Empty;

            var content = root.TryGetProperty("message", out var message) &&
                          message.TryGetProperty("content", out var nestedContent)
                ? nestedContent
                : root.TryGetProperty("content", out var directContent)
                    ? directContent
                    : default;
            if (content.ValueKind != JsonValueKind.Array)
                return string.Empty;

            var result = new StringBuilder();
            foreach (var block in content.EnumerateArray())
            {
                var blockType = GetString(block, "type");
                if (blockType == "text")
                {
                    var text = GetString(block, "text");
                    if (text is not null)
                        result.Append(text);
                }
                else if (blockType is "toolRequest" or "tool_request")
                {
                    var tool = block.TryGetProperty("toolRequest", out var request)
                        ? GetString(request, "name")
                        : GetString(block, "name");
                    if (!string.IsNullOrWhiteSpace(tool))
                        result.Append($"\n> 🔧 *Running tool:* `{tool}`");
                }
            }
            return result.ToString();
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private string CancelRun(string? requestedSessionKey, string currentSessionKey)
    {
        var targetSessionKey = requestedSessionKey ?? currentSessionKey;
        if (!_activeProcesses.TryGetValue(targetSessionKey, out var process) &&
            requestedSessionKey is null &&
            _activeProcesses.Count == 1)
        {
            var activeRun = _activeProcesses.First();
            targetSessionKey = activeRun.Key;
            process = activeRun.Value;
        }

        if (process is null)
            return _activeProcesses.IsEmpty
                ? "No active Goose run was found."
                : "Specify a session key to cancel one of the active Goose runs.";
        TryKill(process);
        return $"Cancelled active run `{targetSessionKey}`.";
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    private string ResolveWorkingDirectory(string? requestedDirectory)
    {
        var directory = string.IsNullOrWhiteSpace(requestedDirectory)
            ? configuration["Goose:DefaultWorkspace"]
            : requestedDirectory;
        if (string.IsNullOrWhiteSpace(directory))
            directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Directory.Exists(directory) ? directory : Directory.GetCurrentDirectory();
    }

    private string ResolveBinaryPath()
    {
        var configuredPath = configuration["Goose:BinaryPath"];
        return !string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath)
            ? configuredPath
            : "goose";
    }

    private static string GetGooseConfigPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "goose", "config.yaml");

    private static string? ReadConfigValue(string configPath, string key)
    {
        try
        {
            var line = File.ReadLines(configPath)
                .FirstOrDefault(value => Regex.IsMatch(value, $@"^\s*{Regex.Escape(key)}\s*:"));
            if (line is null)
                return null;
            var value = line[(line.IndexOf(':') + 1)..].Trim();
            return value.Length >= 2 && value[0] == '"' && value[^1] == '"'
                ? value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal)
                : value.Trim('\'');
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task UpdateGooseConfigAsync(string key, string value, CancellationToken cancellationToken)
    {
        var path = GetGooseConfigPath();
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var lines = File.Exists(path)
            ? (await File.ReadAllLinesAsync(path, cancellationToken)).ToList()
            : [];
        var pattern = new Regex($@"^\s*{Regex.Escape(key)}\s*:.*$", RegexOptions.CultureInvariant);
        var index = lines.FindIndex(line => pattern.IsMatch(line));
        var replacement = $"{key}: {JsonSerializer.Serialize(value)}";
        if (index >= 0)
            lines[index] = replacement;
        else
            lines.Add(replacement);

        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllLinesAsync(temporaryPath, lines, cancellationToken);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private const string HelpText = """
        Usage:
        /goose <prompt> | --dir <path> | --ext <list> | --no-session
        /goose -r <session> <prompt>
        /goose recipe list | recipe run <name> [key=value ...]
        /goose schedule list | add <id> "<cron>" <recipe> | run <id> | remove <id>
        /goose sessions | mode <auto|smart_approve|chat> | model [current|list]
        /goose model search <query> | set <repo:quant> | replace <old> <new> | delete <model>
        /goose cancel [session_key] | status | help
        Reply in a Goose thread to resume its session.
        """;
}
