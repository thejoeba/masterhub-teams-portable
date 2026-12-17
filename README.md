# masterhub-teams-portable

Microsoft Teams on a Cooler Master MasterHUB, for one Windows user, with no admin rights,
no Python and no PowerShell needed. It adds to OpenMasterHUB (the
community MasterHUB service, installed separately):

- **Teams key** with a red count of unread chats; a press opens Teams and the People page.
  During a call, the key under it shows **Call** and takes you to the call controls.
- **People page**: your Teams chats. Until you give anyone a key, your most recent chats fill
  the page, with initials (or a group icon) and presence dots; a press opens the chat. Give a
  person or group a key (see the example in config.toml) and it shows their presence dot and
  turns purple with "new" while their chat is unread. Unread chats from people without a key
  appear on the second row by themselves.
- **Call page**: mute, camera, raise hand, share and leave, lit to show whether mute and
  camera are on, and the people in the call. Hold **Raise hand** for half a second for the
  meeting reactions (Like, Love, Applause, Laugh, Surprised), then tap one.
- **Mic ring** on the bottom-left knob: green while the mic is live, red while muted (Teams'
  own mute counts). A press mutes or unmutes.
- **Dial**: the volume while nothing is playing (and for 2 s after a change), what's playing
  otherwise; "Muted" while muted. The play/pause key shows a faded play button when nothing
  is playing.

It reads Teams through Windows' accessibility interface (UI Automation): nothing is sent
anywhere, and it needs no Teams sign-in or API access of its own.

## What you need

- Windows 10 or 11, with the **new Teams desktop app** (ms-teams.exe).
- **OpenMasterHUB**, installed for your user, with the MasterHUB plugged in.

## Install

1. Download `masterhub-teams-portable.zip` from the
   [latest release](https://github.com/thejoeba/masterhub-teams-portable/releases/latest)
   and unzip it anywhere (Downloads is fine).
2. Double-click `omh-teams\setup.cmd`.

Setup copies everything to `%LOCALAPPDATA%\omh-teams`, puts the icons and the starter config
in `%APPDATA%\openmasterhub`, adds **MasterHUB Teams** to your Startup folder (so it starts at
sign-in; a console window flashes for a moment then) and starts it.

If you already have an OpenMasterHUB `config.toml`, setup leaves it alone and writes the
Teams config beside it as `config.omh-teams.toml`. To use the Teams config instead, run
`setup.cmd /replace`: your old config is saved as `config.before-omh-teams.toml` first.

To update, download the latest release, unzip it and run its `setup.cmd` again.

## Uninstall

Run `%LOCALAPPDATA%\omh-teams\uninstall.cmd`. It stops both programs and removes the Startup
entry, the folder, the Teams icons and the Teams config. If setup replaced your config.toml,
your old one is put back.

## What's in it

| | |
|---|---|
| `omh-winaudio.exe` | Reads volume, mic and the Teams app (call state, chats) and serves them on `127.0.0.1:47811` (this PC only). Log: `omh-winaudio.log` beside it. |
| `agent\omh-agent.exe` | Draws the keys, dial and knob ring through OpenMasterHUB. Log: `%LOCALAPPDATA%\openmasterhub\omh-agent.log`. |
| `agent\modules\` | The agent's Python modules, loaded from here at start (edit and restart to change them). |
| `config\` | The starter `config.toml`, `agent.toml` and the icons. |

Neither program needs admin rights, opens a port to the network or adds a firewall rule.

### Troubleshooting

- **Keys stay blank**: check that OpenMasterHUB is running, then look at the two logs.
- **Teams isn't seen**: it has to be the new Teams desktop app, not Teams in a browser.
- `agent\omh-agent.exe --selftest` writes `agent\selftest.log`, which shows whether the
  modules load and can draw.

## Building

On Windows with Python 3.12 (the `py` launcher): run `build.cmd`. It compiles
`src\winaudio\*.cs` with the .NET Framework compiler that ships with Windows (`csc.exe`),
freezes `src\agent_main.py` with PyInstaller (with pycairo, Pillow and the winrt media
packages) in a venv under `build\`, then writes `dist\omh-teams\` and
`release\masterhub-teams-portable.zip` (attach that to a GitHub release; `release\` isn't committed).

For testing next to another copy, these override the defaults: `omh-winaudio.exe --port N`
with `OMH_WINAUDIO_PORT=N` for the agent, `OMH_HUB_PIPE` (the hub's named pipe),
`OMH_MASTERHUBD` (the masterhubd.exe used for profile switches) and `OMH_NO_START=1` (setup
doesn't start the programs).

## Licences

The Teams call icons are from Microsoft's
[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) and the reaction
icons from [Fluent Emoji](https://github.com/microsoft/fluentui-emoji), both MIT; their
licences are in `config\icons\teams`.
