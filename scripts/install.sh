#!/usr/bin/env bash
set -Eeuo pipefail

readonly DEFAULT_REPOSITORY="dahln/LUNA"
readonly MODEL_NAME="bartowski/Qwen2.5-Coder-7B-Instruct-GGUF:Q4_K_M"
readonly INSTALL_DIRECTORY="/opt/goose-slack-bridge"
readonly CONFIG_DIRECTORY="/etc/goose-slack-bridge"
readonly SERVICE_FILE="/etc/systemd/system/goose-slack-bridge.service"
readonly ENVIRONMENT_FILE="${CONFIG_DIRECTORY}/env"
readonly RELEASE_ASSET="goose-slack-bridge-linux-arm64.tar.gz"

TARGET_USER="${SUDO_USER:-${USER:-}}"
GITHUB_REPO="${GITHUB_REPO:-$DEFAULT_REPOSITORY}"

fail() {
    printf 'Error: %s\n' "$*" >&2
    exit 1
}

[[ "$(uname -m)" == "aarch64" ]] || fail "This release is for 64-bit ARM Linux (aarch64)."
[[ -n "$TARGET_USER" ]] || fail "Unable to determine the target user."
[[ "$GITHUB_REPO" =~ ^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ ]] || fail "GITHUB_REPO must be in owner/repository form."

TARGET_ENTRY="$(getent passwd "$TARGET_USER" || true)"
[[ -n "$TARGET_ENTRY" ]] || fail "Could not find account '$TARGET_USER'."
TARGET_HOME="$(cut -d: -f6 <<< "$TARGET_ENTRY")"
[[ -n "$TARGET_HOME" && -d "$TARGET_HOME" ]] || fail "Could not resolve a home directory for '$TARGET_USER'."
TARGET_PATH="${TARGET_HOME}/.local/bin:/usr/local/bin:/usr/bin:/bin"

run_root() {
    if (( EUID == 0 )); then
        "$@"
    else
        sudo "$@"
    fi
}

as_target_user() {
    if (( EUID == 0 )); then
        runuser -u "$TARGET_USER" -- env HOME="$TARGET_HOME" PATH="$TARGET_PATH" "$@"
    else
        sudo -u "$TARGET_USER" env HOME="$TARGET_HOME" PATH="$TARGET_PATH" "$@"
    fi
}

printf 'Installing Goose Slack Bridge for %s...\n' "$TARGET_USER"
run_root apt-get update -qq
run_root apt-get install -y -qq curl bzip2 jq tar ca-certificates

if as_target_user bash -c 'command -v goose >/dev/null 2>&1'; then
    printf 'Updating existing Goose CLI...\n'
    as_target_user goose update
else
    printf 'Installing Goose CLI...\n'
    curl -fsSL https://github.com/aaif-goose/goose/releases/download/stable/download_cli.sh |
        as_target_user env CONFIGURE=false bash
fi

printf 'Downloading the default local model (this may take a while)...\n'
as_target_user env GOOSE_DISABLE_KEYRING=1 goose local-models download "$MODEL_NAME"
as_target_user mkdir -p "${TARGET_HOME}/.config/goose" "${TARGET_HOME}/workspace"
as_target_user tee "${TARGET_HOME}/.config/goose/config.yaml" >/dev/null <<YAML
GOOSE_PROVIDER: local
GOOSE_MODEL: ${MODEL_NAME}
GOOSE_MODE: auto
GOOSE_CONTEXT_LIMIT: 8192
extensions:
  developer:
    enabled: true
    name: developer
    type: builtin
    bundled: true
    timeout: 300
YAML

release_json="$(mktemp)"
release_archive="$(mktemp)"
trap 'rm -f "$release_json" "$release_archive"' EXIT
curl -fsSL "https://api.github.com/repos/${GITHUB_REPO}/releases/latest" -o "$release_json"
asset_url="$(jq -er --arg asset "$RELEASE_ASSET" '.assets[] | select(.name == $asset) | .browser_download_url' "$release_json")" ||
    fail "The latest GitHub release does not contain ${RELEASE_ASSET}."
curl -fsSL "$asset_url" -o "$release_archive"
if tar -tzf "$release_archive" | grep -Eq '(^/|(^|/)\.\.(/|$))'; then
    fail "The release archive contains an unsafe path."
fi

run_root install -d -m 755 "$INSTALL_DIRECTORY"
run_root tar -xzf "$release_archive" --no-same-owner -C "$INSTALL_DIRECTORY"
run_root chmod 755 "${INSTALL_DIRECTORY}/GooseSlackBridge"

[[ -r /dev/tty ]] || fail "A terminal is required to enter the Slack credentials."
printf 'Enter the Slack app credentials for this bridge.\n'
read -r -s -p "Slack bot token (xoxb-...): " SLACK_BOT_TOKEN </dev/tty
printf '\n' >/dev/tty
read -r -s -p "Slack app-level token (xapp-...): " SLACK_APP_TOKEN </dev/tty
printf '\n' >/dev/tty
read -r -p "Allowed Slack user ID (U...): " SLACK_ALLOWED_USER_ID </dev/tty
printf '\n' >/dev/tty

[[ "$SLACK_BOT_TOKEN" =~ ^xoxb-[A-Za-z0-9-]+$ ]] || fail "The bot token must start with xoxb- and contain only token characters."
[[ "$SLACK_APP_TOKEN" =~ ^xapp-[A-Za-z0-9-]+$ ]] || fail "The app token must start with xapp- and contain only token characters."
[[ "$SLACK_ALLOWED_USER_ID" =~ ^U[A-Z0-9]+$ ]] || fail "The allowed user ID must start with U and contain only uppercase letters and digits."

run_root install -d -m 755 "$CONFIG_DIRECTORY"
printf 'Slack__BotToken=%s\nSlack__AppToken=%s\nSlack__AllowedUserId=%s\n' \
    "$SLACK_BOT_TOKEN" "$SLACK_APP_TOKEN" "$SLACK_ALLOWED_USER_ID" |
    run_root tee "$ENVIRONMENT_FILE" >/dev/null
run_root chmod 600 "$ENVIRONMENT_FILE"
unset SLACK_BOT_TOKEN SLACK_APP_TOKEN SLACK_ALLOWED_USER_ID

run_root tee "$SERVICE_FILE" >/dev/null <<UNIT
[Unit]
Description=Goose Slack Bridge
After=network-online.target
Wants=network-online.target

[Service]
Type=notify
User=${TARGET_USER}
WorkingDirectory=${TARGET_HOME}/workspace
Environment=HOME=${TARGET_HOME}
Environment=PATH=${TARGET_PATH}
Environment=Goose__BinaryPath=${TARGET_HOME}/.local/bin/goose
Environment=Goose__DefaultWorkspace=${TARGET_HOME}/workspace
EnvironmentFile=${ENVIRONMENT_FILE}
ExecStart=${INSTALL_DIRECTORY}/GooseSlackBridge
Restart=always
RestartSec=5

[Install]
WantedBy=multi-user.target
UNIT

run_root chown root:root "$ENVIRONMENT_FILE"
run_root systemctl daemon-reload
run_root systemctl enable --now goose-slack-bridge
as_target_user env GOOSE_DISABLE_KEYRING=1 goose info --check
run_root systemctl status --no-pager goose-slack-bridge
