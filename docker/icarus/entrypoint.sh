#!/bin/bash
set -euo pipefail

if [[ $(id -u) == 0 ]]; then
    uid=${ICARUS_UID:-$(id -u icarus)}
    gid=${ICARUS_GID:-$(id -g icarus)}
    if [[ ! $uid =~ ^[1-9][0-9]*$ || ! $gid =~ ^[1-9][0-9]*$ ]]; then
        echo "ICARUS_UID and ICARUS_GID must be positive integers." >&2
        exit 1
    fi
    if [[ $gid != "$(id -g icarus)" ]]; then
        groupmod --non-unique --gid "$gid" icarus
    fi
    if [[ $uid != "$(id -u icarus)" ]]; then
        usermod --uid "$uid" icarus
    fi
    if [[ $(stat -c '%u:%g' "$HOME") != "$uid:$gid" ]]; then
        chown icarus:icarus "$HOME"
    fi
    # Docker creates the bind-mount directory as root on first launch.
    if [[ $(stat -c '%u:%g' /data) == 0:0 ]]; then
        chown icarus:icarus /data
    fi
    exec gosu icarus "$0"
fi

if [[ ! -w /data || ! -w $HOME ]]; then
    echo "Cannot write to the data or runtime mount as $(id -u):$(id -g). Check ICARUS_UID, ICARUS_GID, and directory ownership." >&2
    exit 1
fi

umask 077
config=/data/Saved/Config/WindowsServer/ServerSettings.ini
mkdir -p "$(dirname "$config")"
if [[ ! -e $config ]]; then
    admin_password=$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')
    temp_config=$(mktemp "${config}.XXXXXX")
    cat >"$temp_config" <<EOF
[/Script/Icarus.DedicatedServerSettings]
AdminPassword=$admin_password
JoinPassword=
MaxPlayers=8
ResumeProspect=True
LoadProspect=
ShutdownIfNotJoinedFor=300.000000
ShutdownIfEmptyFor=300.000000
AllowNonAdminsToLaunchProspects=True
AllowNonAdminsToDeleteProspects=False
SaveGameOnExit=True
EOF
    mv -n "$temp_config" "$config"
    rm -f "$temp_config"
    echo "Server settings created at $config. An admin password was generated."
fi

steamcmd=$HOME/steamcmd
game=$HOME/game
server_exe=$game/Icarus/Binaries/Win64/IcarusServer-Win64-Shipping.exe
if [[ ! -x $steamcmd/steamcmd.sh ]]; then
    mkdir -p "$steamcmd"
    cp -R /opt/steamcmd/. "$steamcmd/"
fi
if [[ ! -x $steamcmd/linux64/steamcmd ]]; then
    # Valve's bootstrap archive starts as 32-bit and installs the 64-bit client on update.
    STEAM_PLATFORM=linux32 "$steamcmd/steamcmd.sh" -updateonly || [[ -x $steamcmd/linux64/steamcmd ]]
fi

echo "Installing or updating Icarus Dedicated Server (Steam app 2089300)..."
STEAM_PLATFORM=linux64 "$steamcmd/steamcmd.sh" +@ShutdownOnFailedCommand 1 +@sSteamCmdForcePlatformType windows \
    +force_install_dir "$game" +login anonymous +app_update 2089300 +quit
if [[ ! -s $server_exe ]]; then
    echo "SteamCMD did not install $server_exe." >&2
    exit 1
fi

cd "$game"
Xvfb "$DISPLAY" -nolisten tcp &
exec wine "$server_exe" -Log -stdout -FullStdOutLogOutput -unattended -nullrhi \
    '-UserDir=Z:\data' "-SteamServerName=$ICARUS_SERVER_NAME" \
    "-Port=$ICARUS_GAME_PORT" "-QueryPort=$ICARUS_QUERY_PORT"
