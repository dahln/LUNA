# Goose Slack Bridge

Goose Slack Bridge runs Goose CLI on a Raspberry Pi 5 and exposes its interactive sessions, recipes, schedules, execution modes, and local GGUF model management through Slack Socket Mode. Slack connections are outbound only; the service does not require an inbound port or reverse proxy.

The service is a .NET 10 `linux-arm64` systemd daemon. Its release binary is self-contained, so the Pi does not need the .NET SDK. The Slack bot token, app-level token, and allowed user ID are read from `/etc/goose-slack-bridge/env`; no credentials belong in this repository.

You **do not need to install the Slack desktop or mobile app on the Pi**. Create the Slack app and use Slack in a browser on another computer; only Goose and this bridge run on the Pi. The Pi needs outbound internet access to connect to Slack.

## Raspberry Pi 5 quick install

First complete steps 1-7 of [Slack app setup](#configure-the-slack-app) on a computer with a browser. Then open a terminal on the Pi (or connect to it over SSH) and run this command as the Linux account that should own Goose and the service. It uses `sudo` to install system packages and register the daemon, downloads the default GGUF model, and prompts for the three Slack values:

```bash
curl -fsSL https://raw.githubusercontent.com/dahln/LUNA/main/scripts/install.sh | bash
```

To install from a fork, set `GITHUB_REPO=owner/repository` before running the installer. It accepts 64-bit ARM Linux (`aarch64`) and installs the latest GitHub Release archive.

## Configure the Slack app

Do these steps in a browser on any computer; nothing in this section requires a Slack client on the Pi. You need a Slack workspace where you have permission to create and install apps, or an administrator who can approve the installation.

1. **Create the app.** Sign in at [Slack app management](https://api.slack.com/apps), select **Create New App**, then **From scratch**. Name it (for example, `Goose Bridge`), select your workspace, and create the app.
2. **Enable Socket Mode.** In the app settings sidebar, open **Socket Mode** and turn it on. When prompted, name the app-level token (for example, `socket`) and add the `connections:write` scope. Generate and copy the token starting with `xapp-`. If you are not prompted, create it under **Basic Information > App-Level Tokens > Generate Token and Scopes**. Keep it private.
3. **Add bot permissions.** Open **OAuth & Permissions**. Under **Scopes > Bot Token Scopes**, add:
   - `commands` for the slash command
   - `chat:write` to post and update responses
   - `channels:history` for replies in public channels
   - `groups:history` for replies in private channels
   - `im:history` for replies in direct messages
4. **Create the command.** Open **Slash Commands**, select **Create New Command**, and enter `/goose` as the command. Supply a short description such as `Run Goose` and save. With Socket Mode enabled, no Request URL or public endpoint is needed.
5. **Subscribe to replies.** In the Slack app settings sidebar, select **Event Subscriptions**, and turn on **Enable Events**. Expand **Subscribe to bot events**, select **Add Bot User Event**, and add `message.channels`, `message.groups`, and `message.im`. Select **Save Changes**. These events let the bridge receive thread replies. Socket Mode does not require an event Request URL.
6. **Install the app in your workspace.** In the Slack app settings sidebar, select **OAuth & Permissions**, then **Install to Workspace**, and authorize the requested permissions. If Slack requires approval, have a workspace administrator approve it. Return to **OAuth & Permissions** and copy the **Bot User OAuth Token** beginning with `xoxb-`. Reinstall the app if Slack asks you to after changing scopes or subscriptions.
7. **Find your member ID.** Open your Slack workspace in your browser, open your own profile, select the three-dot menu, and choose **Copy member ID**. It starts with `U`; it is not your display name.
8. **Enter the credentials on the Pi.** Follow [Enter Slack credentials on the Pi](#enter-slack-credentials-on-the-pi) below. Only the member whose ID you enter can use the bridge.
9. **Try it in Slack.** In your browser, invite the bot to a channel with `/invite @Goose Bridge` (using the bot's actual name), or open a direct message with the bot. Send `/goose status` to check the connection, then try `/goose hello`. Reply in the resulting Goose message's thread to continue the session.

## Enter Slack credentials on the Pi

The bridge's service reads its credentials from **`/etc/goose-slack-bridge/env` on the Pi**. Do not put them in the repository or `appsettings.json`. Treat both tokens like passwords and do not post them in Slack.

### First installation

On the Pi, or in an SSH terminal connected to the Pi, run the [quick install command](#raspberry-pi-5-quick-install). After installing Goose and downloading the model, the installer asks for these values in this order:

| Installer prompt | What to paste |
| --- | --- |
| `Slack bot token (xoxb-...):` | The **Bot User OAuth Token** from Slack app settings > **OAuth & Permissions**. |
| `Slack app-level token (xapp-...):` | The app-level token created when enabling Socket Mode in step 2. |
| `Allowed Slack user ID (U...):` | Your member ID copied from your Slack profile in step 7. |

Press Enter after each value. The two tokens do not appear on screen while you paste or type them; this is normal. The installer creates `/etc/goose-slack-bridge/env` and starts the service. You do not need to edit the file yourself during installation.

### Change credentials after installation

On the Pi, open the existing configuration file:

```bash
sudo nano /etc/goose-slack-bridge/env
```

Replace the values after the `=` signs with your actual values, keeping the names and double underscores exactly as shown:

```text
Slack__BotToken=xoxb-your-bot-token
Slack__AppToken=xapp-your-app-level-token
Slack__AllowedUserId=UYOURMEMBERID
```

These are placeholders, not working credentials. In nano, press **Ctrl+O**, then **Enter** to save, and **Ctrl+X** to exit. Restrict access to the file and restart the service so it reads the changes:

```bash
sudo chmod 600 /etc/goose-slack-bridge/env
sudo systemctl restart goose-slack-bridge
sudo systemctl status goose-slack-bridge
```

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

To change credentials, follow [Change credentials after installation](#change-credentials-after-installation). Verify that the configured user ID is the member ID (not a display name), that the bot is installed and invited to the channel, and that Socket Mode plus the required event subscriptions and scopes are enabled.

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
