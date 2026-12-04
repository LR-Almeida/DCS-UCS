DCS-UCS Server (standalone)
===========================

UCS-Server relays cockpit sync between the UCS-Client of each crew member. It does not need DCS: it can
run on the PC of one of the players, on the machine of a DCS dedicated server, or on a VPS / home server.
Players enter its address in UCS-Client (General tab) or receive it from the DCS server (Auto-Connect).

No .NET install needed (self-contained). Default port: UDP 5055.


Windows (DCS-UCS-Server-<version>-win-x64.zip)
----------------------------------------------
1. Extract the zip to any folder and run UCS-Server.exe.
2. Allow UDP 5055 in the Windows Firewall (Windows asks on the first run) and, for players over the
   internet, forward UDP 5055 on your router to this PC.
Log: Saved Games\DCS\Logs\UCS\UCS-Server.log (or %APPDATA%\DCS-UCS\logs when DCS is not installed).


Linux x64 (DCS-UCS-Server-<version>-linux-x64.tar.gz)
-----------------------------------------------------
    tar -xzf DCS-UCS-Server-<version>-linux-x64.tar.gz
    cd DCS-UCS-Server
    ./UCS-Server                 # or: ./UCS-Server --port 5055

Open UDP 5055 in the firewall (ufw: "sudo ufw allow 5055/udp"; on a VPS also in the provider's
firewall / security group). Log: ~/.config/DCS-UCS/logs/UCS-Server.log

To run it as a service (systemd), /etc/systemd/system/ucs-server.service:

    [Unit]
    Description=DCS-UCS Server
    After=network-online.target
    Wants=network-online.target

    [Service]
    User=ucs
    WorkingDirectory=/opt/DCS-UCS-Server
    ExecStart=/opt/DCS-UCS-Server/UCS-Server
    Restart=on-failure

    [Install]
    WantedBy=multi-user.target

then "sudo systemctl enable --now ucs-server" and "journalctl -u ucs-server -f" for the output.


Options
-------
    --port <n>          UDP port (default 5055)
    --config <file>     configuration file (default: server_config.json next to the program,
                        created on the first run)

server_config.json also has "DetectPublicIp" (shows the public address to give to players, via
api.ipify.org) and "CheckForUpdates" (new version notice, via api.github.com). Set them to false to
never contact those services.


Auto-Connect from a DCS server (optional, Server-Files folder)
--------------------------------------------------------------
On the machine that runs the DCS server (not needed on a VPS without DCS):
1. Copy UCS-ServerHook.lua and UCS-AutoConnect.cfg to Saved Games\DCS.server\Scripts\Hooks\
   (dedicated server) or Saved Games\DCS\Scripts\Hooks\ (hosting from the game).
2. Put the address of this UCS-Server in UCS-AutoConnect.cfg (e.g. myserver.ddns.net:5055).
3. Restart the DCS server. Players with "Accept Auto-Connect from the DCS server" checked in UCS-Client
   connect to the UCS server by themselves when they join.

Every crew member and the server should run the same UCS version.
More: https://github.com/LR-Almeida/DCS-UCS
