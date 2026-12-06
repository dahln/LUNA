# Goose Slack Bridge

Goose Slack Bridge runs Goose CLI on a Raspberry Pi 5 and exposes its interactive sessions, recipes, schedules, execution modes, and local GGUF model management through Slack Socket Mode. Slack connections are outbound only; the service does not require an inbound port or reverse proxy.

The service is a .NET 10 `linux-arm64` systemd daemon. Its release binary is self-contained, so the Pi does not need the .NET SDK. The Slack bot token, app-level token, and allowed user ID are read from `/etc/goose-slack-bridge/env`; no credentials belong in this repository.

## Raspberry Pi 5 quick install

Run this command as the Linux account that should own Goose and the service. It uses `sudo` to install system packages and register the daemon, downloads the default GGUF model, and prompts for only the three Slack credentials:

```bash
curl -fsSL https://raw.githubusercontent.com/dahln/LUNA/main/scripts/install.sh | bash
```

To install from a fork, set `GITHUB_REPO=owner/repository` before running the installer. It accepts 64-bit ARM Linux (`aarch64`) and installs the latest GitHub Release archive.

## Configure the Slack app

1. Create a Slack app in the workspace where the bridge will be used.
2. Under **Socket Mode**, enable Socket Mode and create an app-level token (`xapp-...`) with `connections:write`.
3. Under **OAuth & Permissions**, add these bot token scopes:
   - `commands`
   - `chat:write`
   - `channels:history`
   - `groups:history`
   - `im:history`
4. Install or reinstall the app to the workspace and copy its bot token (`xoxb-...`).
5. Under **Slash Commands**, create `/goose`. Socket Mode delivers slash commands over the WebSocket; the service does not host or receive HTTP requests.
6. Under **Event Subscriptions**, enable events and subscribe to these bot events:
   - `message.channels`
   - `message.groups`
   - `message.im`
7. Invite the bot to the public or private channels where it should respond. Obtain your Slack member ID (starts with `U`) from your Slack profile.
8. Run the installer and enter the bot token, app-level token, and the one allowed member ID. Requests from other users are rejected or ignored.

## `/goose` command reference

The slash command returns an acknowledgement immediately. The response is then posted to a new thread, where progress is updated. Reply in that thread to resume its Goose session automatically.

| Command | Action |
| --- | --- |
| `/goose <prompt>` | Start a new named Goose session in a thread. |
| `/goose -r <session> <prompt>` | Resume the named session. `--resume` resumes the current thread session. |
| `/goose --name <session> <prompt>` | Choose a session name. |
| `/goose --dir <path> <prompt>` | Run in a specified working directory. |
| `/goose --ext developer,git <prompt>` | Enable built-in extensions for that run. |
| `/goose --provider <provider> --model <model> <prompt>` | Override provider and/or model for that run. |
| `/goose --no-session <prompt>` | Run without saving a session. |
| `/goose recipe list` | List recipes. |
| `/goose recipe run <name> [key=value ...]` | Run a recipe with parameters. |
| `/goose schedule list` | List scheduled recipes. |
| `/goose schedule add <id> "<cron>" <recipe>` | Add a scheduled recipe. |
| `/goose schedule run <id>` | Run a schedule immediately. |
| `/goose schedule remove <id>` | Remove a schedule. |
| `/goose sessions` | List the 10 most recent Goose sessions. |
| `/goose mode auto\|smart_approve\|chat` | Set the mode for subsequent runs until the service restarts. |
| `/goose model` (or `current` / `list`) | Show the configured provider, model, and downloaded local models. |
| `/goose model search <query>` | Search for local GGUF models. |
| `/goose model set <repo:quant>` | Download and activate a local model. |
| `/goose model replace <old> <repo:quant>` | Download and activate a replacement before deleting the old model. |
| `/goose model delete <model>` | Delete a downloaded local model. |
| `/goose <provider> <model>` | Set a provider/model override for subsequent runs. |
| `/goose cancel [session_key]` | Cancel a tracked run. |
| `/goose status` | Show Goose version, system load, CPU temperature when available, and active run count. |
| `/goose help` | Show command usage. |

Subcommands such as recipes and model management can also be sent as replies inside an existing Goose thread.

## Service management and troubleshooting

```bash
sudo systemctl status goose-slack-bridge
sudo journalctl -u goose-slack-bridge -f
sudo systemctl restart goose-slack-bridge
```

To update credentials, edit `/etc/goose-slack-bridge/env` without sharing or committing the file:

```bash
sudo nano /etc/goose-slack-bridge/env
sudo chmod 600 /etc/goose-slack-bridge/env
sudo systemctl restart goose-slack-bridge
```

The environment file contains `Slack__BotToken`, `Slack__AppToken`, and `Slack__AllowedUserId`. Verify that the configured user ID is the member ID (not a display name), that the bot is installed and invited to the channel, and that Socket Mode plus the required event subscriptions and scopes are enabled.

Goose runs as the Linux account selected during installation. Its CLI, configuration, local model files, and workspace are kept under that account's home directory. The default workspace is `~/workspace`; individual requests may select another existing directory with `--dir`.

## Development

Build and test with the .NET 10 SDK:

```bash
dotnet build
dotnet test
```

Publish a self-contained Pi binary:

```bash
dotnet publish src/GooseSlackBridge/GooseSlackBridge.csproj \
  -c Release -r linux-arm64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true
```

Pushing a `v*` tag or manually running the release workflow publishes `goose-slack-bridge-linux-arm64.tar.gz`.
