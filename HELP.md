# UC_MQTT User Manual

A UCCNC plugin that publishes machine state to an MQTT broker, with Home Assistant discovery support.

## Table of Contents

1. [Installation](#installation)
2. [Initial Setup](#initial-setup)
3. [Connection Settings](#connection-settings)
4. [Message Setup](#message-setup)
5. [Custom LED Monitoring](#custom-led-monitoring)
6. [Publishing Status](#publishing-status)
7. [Home Assistant Discovery](#home-assistant-discovery)
8. [Dust Collector Integration](#dust-collector-integration)
9. [Testing and Troubleshooting](#testing-and-troubleshooting)
10. [MQTT Topic Reference](#mqtt-topic-reference)

## Installation

### Prebuilt Binaries

The `bin/` folder contains a Release build with all dependencies:

1. Copy `UC_MQTT.dll` into UCCNC's `Plugins` folder (e.g., `C:\UCCNC\Plugins\`)
2. Copy `M2Mqtt.Net.dll` and `Newtonsoft.Json.dll` into the UCCNC install folder itself (one level up from `Plugins`, next to `UCCNC.exe`)

**Note:** The proprietary UCCNC files (`Plugininterface.dll`, etc.) are not included and must come from your UCCNC installation.

### Building from Source

1. Install UCCNC, or locate its `Plugininterface.dll`
2. Open `UC_MQTT.sln` in Visual Studio (NuGet restores M2Mqtt and Newtonsoft.Json)
3. Build, pointing at your UCCNC folder if it isn't `C:\UCCNC`:
   ```
   msbuild UC_MQTT.sln /p:UCCNCDir="C:\path\to\UCCNC"
   ```
4. Copy `UC_MQTT.dll` into UCCNC's `Plugins` folder, and `M2Mqtt.Net.dll` and `Newtonsoft.Json.dll` into the UCCNC install folder (one level up, next to `UCCNC.exe`)

### Loading the Plugin

1. Start UCCNC
2. Go to **Config** → **Plugins** → **Plugin settings**
3. Find "UC_MQTT" in the plugin list and check the box to enable it
4. The plugin's UI appears automatically when the plugin loads

## Initial Setup

When the plugin loads for the first time:

1. The plugin window appears with the **Connection** tab active
2. Enter your MQTT broker details (see [Connection Settings](#connection-settings))
3. Click **Connect** to test the connection
4. Once connected, go to the **Message Setup** tab to configure which status messages to publish
5. Click **Enable** (or check "Auto-enable on startup") to start publishing

**Tray Icon:** The plugin minimizes to the system tray. Double-click the tray icon to toggle publishing on/off. Right-click for the context menu (Show, Enable/Disable, Exit).

## Connection Settings

**Tab:** Connection

| Setting | Description | Default |
|---------|-------------|---------|
| **Broker** | Host name or IP address of your MQTT broker (e.g., `192.168.1.50` or `homeassistant.local`) | `localhost` |
| **Port** | TCP port of the broker. Standard unencrypted MQTT port is 1883. Leave blank to use 1883. | `1883` |
| **Broker requires login** | Check if your broker requires authentication (user name and password) | Unchecked |
| **User** | MQTT user name (only used when "Broker requires login" is checked) | (empty) |
| **Password** | MQTT password (only used when "Broker requires login" is checked). Stored encrypted for the current Windows user. | (empty) |
| **Machine name** | Name used as the first part of every topic this plugin publishes: `<name>/<entity>/state`. Also the device name shown in Home Assistant. | `UCCNC` |
| **Auto-connect on startup** | Connect to the broker automatically when UCCNC starts and loads this plugin | Unchecked |
| **Auto-enable publishing on startup** | Start publishing status automatically at startup (after connecting) | Unchecked |

**Buttons:**
- **Connect** — Connect to the broker using the settings above
- **Disconnect** — Disconnect from the broker
- **Publish Discovery** — Publish Home Assistant MQTT Discovery messages so the machine's sensors appear automatically in Home Assistant (requires connection)

**Status Bar:** The bottom of the window shows connection status (e.g., "Connected to 'localhost'", "Connection Lost", "Reconnecting...").

## Message Setup

**Tab:** Message Setup

This tab controls which status messages are published and when.

### Status Messages

Check the boxes to enable publishing for each status:

| Checkbox | Topic | Payload Values | Notes |
|----------|-------|----------------|-------|
| **Estop/Reset** | `<machine>/estop_status/state` | `Estop`, `Cleared` | Reports 'Estop' when either the reset signal (LED 25) or estop signal (LED 36) is active. Works for machines where reset is momentary. If your machine's reset signal stays active during estop, you may see false 'Estop' reports after clearing — in that case, monitor only LED 36 via a custom LED row instead. |
| **Limit Switch Hit** | `<machine>/limit_status/state` | `Hard Limit`, `Soft Limit`, `Cleared` | Reports which limit is active |
| **Finished (Cycle done)** | `<machine>/run_status/state` | `Running`, `Idle` | Reports run state while a G-code file is running |
| **Spindle on/off** | `<machine>/spindle_status/state` | `Running`, `Idle` | Reports 'Running' when spindle CW or CCW is on |

**Always Published:**
- `<machine>/current_line/state` — Current G-code line number
- `<machine>/percent_complete/state` — Percent of job complete (2 decimals), or `NA` when not running
- `<machine>/run_time/state` — Job run time as shown on the UCCNC job status page

### Update Rate

**Seconds** — Sets how often status is published. Default: 1 second.

### Custom LED Rows

See [Custom LED Monitoring](#custom-led-monitoring) below.

### Dust Collector

| Setting | Description |
|---------|-------------|
| **Dust collector ON at start of run** | When checked, the plugin publishes the ON command to the topic at right when a G-code run starts (RUN LED turns on) |
| **Dust collector OFF at end of run** | When checked, the plugin publishes the OFF command to the topic at right when a G-code run finishes (RUN LED drops) |
| **Dust collector OFF on shutdown** | When checked, the plugin publishes the OFF command when the plugin closes or UCCNC shuts down, so a collector left on by an interrupted run is switched off |
| **ON: / OFF: boxes** | The command payload sent for each event. Defaults are `ON` and `OFF`; change them if your device expects different text |
| **DustCollector Topic** | Topic that receives the dust collector commands (e.g., `DustCollector`) |
| **DC On Test** | Sends the dust collector ON command right now (even if the start-of-run option is unchecked) to test your wiring/automation |
| **DC Off Test** | Sends the dust collector OFF command right now (even if the end-of-run option is unchecked) to test your wiring/automation |

## Custom LED Monitoring

The Message Setup tab includes five rows for monitoring user-defined UCCNC LEDs. Each row can publish a custom message when a specific LED reaches a configured state.

### Configuring a Custom LED Row

For each row (1-5):

1. **Enable** — Check the box to enable monitoring for this row
2. **LED Number** — Select the UCCNC LED number to monitor from the dropdown (1-262, 300-309). See UCCNC's LED codes help file for a complete list.
3. **Trigger State** — Click the button to toggle between "LED ON" (green) and "LED OFF" (red). This sets which LED state counts as the trigger.
4. **Message** — Enter the message text to send when this LED reaches the selected state

**Example:** To publish "Spindle Running" when LED 50 (Spindle CW) turns on:
- Check the enable box for row 1
- Select LED 50 from the dropdown
- Click the trigger button until it shows "LED ON" (green)
- Enter "Spindle Running" in the message box

**Topic:** Messages are published to `<machine>/ledN_state/state` (where N is the row number, 1-5).

**Discovery:** Enabled custom LED rows are automatically announced in Home Assistant discovery when you click "Publish Discovery".

## Publishing Status

### Enabling/Disabling Publishing

**Method 1:** Click the **Enable/Disable** button on the Connection tab (red = disabled, green = enabled)

**Method 2:** Double-click the tray icon to toggle

**Method 3:** Right-click the tray icon → **Enable** or **Disable**

**Requirements:** Publishing requires a broker connection and a valid machine name. If you try to enable without these, the status bar explains what is missing.

### What Gets Published

When publishing is enabled, the plugin publishes status messages at the update rate you configured (default: 1 second). The status bar updates on errors and explicit user actions, but automated status publishes run silently to avoid UI saturation.

**On shutdown:** when the plugin is closed or UCCNC shuts down, every enabled state topic is published with `NA` (while the broker connection is still alive), so Home Assistant and other listeners don't keep showing stale readings from the last session.

### Status Bar Messages

- **Connected to 'broker'** — Successfully connected
- **Connection Lost** — Broker connection dropped; auto-reconnect will attempt
- **Reconnecting in Xs (attempt N/10)** — Auto-reconnect in progress with exponential backoff
- **Connection lost during run - retrying every 60s until reconnected** — The connection dropped while a G-code file was running; the plugin now retries every minute until the broker is back
- **Reconnected successfully** — Auto-reconnect succeeded

**Auto-reconnect behavior:** When the connection drops unexpectedly, the plugin retries with exponential backoff (1s, 2s, 4s, ... up to 10 attempts). If the connection drops while a G-code file is running, it instead retries every minute until the broker is back, so an active run is never left without status publishing and dust collector commands. If the capped retries were exhausted while idle, they restart automatically when the next run begins.
- **Error Sending Message** — Publish failed; error logged to `UC_MQTT_error.log`

## Home Assistant Discovery

The plugin supports Home Assistant MQTT Discovery, which automatically creates sensors for your machine's status messages.

### Publishing Discovery Messages

1. Ensure you're connected to your MQTT broker
2. Click **Publish Discovery** on the Connection tab
3. Home Assistant will automatically create sensors for the machine's status entities (estop, limit, run, spindle, run time, current line and percent complete) and for each enabled custom LED row

### What Gets Announced

Each sensor is announced as a retained `sensor` (QoS 1) on:
```
homeassistant/sensor/<machine>/<entity>/config
```

With:
- `state_topic` set to the matching state topic (e.g., `<machine>/estop_status/state`)
- A device named `<machine>` with manufacturer "CraftyCNC" and model "UC_MQTT"
- Icons for each sensor type (e.g., `mdi:alert-octagon` for estop, `mdi:play-circle` for run status)

### Manual Configuration

If you prefer to configure sensors manually in Home Assistant, use the MQTT topic reference below.

## Dust Collector Integration

The plugin can automatically turn a dust collector on when a G-code run starts and off when it finishes, by publishing `ON`/`OFF` commands to a topic you configure. Dust collector commands always work — they are not tied to status publishing being enabled.

### Setup

1. On the Message Setup tab, check **Dust collector ON at start of run** and/or **Dust collector OFF at end of run**
2. Enter the topic your dust collector listens to (e.g., `DustCollector`)
3. Adjust the **ON:** and **OFF:** command boxes if your device expects different text (defaults are `ON` and `OFF`)
4. Click **DC On Test** and/or **DC Off Test** to test your wiring/automation

### How It Works

- The plugin monitors the RUN LED (LED 54)
- When a G-code program starts (RUN LED turns on), the plugin publishes the ON command to your configured topic
- When a G-code program finishes (RUN LED drops), the plugin publishes the OFF command to your configured topic
- If the **Dust collector OFF on shutdown** option is checked, the OFF command is also published when the plugin closes or UCCNC shuts down, so a collector left on by an interrupted run is switched off
- The dust collector should be configured to listen for these messages and start/shut down accordingly
- Commands are only sent while the plugin is connected to the broker
- If the broker connection drops during a run, the plugin keeps retrying every minute until it reconnects

**Note:** The dust collector itself is not part of this plugin. If you don't have one, the messages are harmless and can be ignored.

## Testing and Troubleshooting

**Tab:** Test

This tab lets you manually publish and subscribe to MQTT topics for testing.

### Publishing Test Messages

1. Enter a topic (e.g., `test/topic`)
2. Enter the message payload
3. Select QoS (0, 1, or 2)
4. Click **Publish Test**

**Clear Retained Message:** Click **Delete Test** to publish an empty retained message to the test topic, which clears any retained message there.

### Subscribing to Topics

1. Enter a topic (e.g., `test/topic` or `#` for all topics)
2. Select QoS (0, 1, or 2)
3. Click **Subscribe**
4. Received messages appear in the box below

Subscriptions are re-applied automatically after a reconnect, so you don't need to subscribe again manually.

**MQTT Wildcards:**
- `+` matches one level (e.g., `test/+/status` matches `test/machine1/status` and `test/machine2/status`)
- `#` matches everything below (e.g., `test/#` matches `test/machine1/status` and `test/machine1/other`)

**Clear:** Click **Clear** to clear the received-messages box.

### Log Files

The plugin logs errors and info messages to:
- `UC_MQTT_error.log` — Errors (connection failures, publish errors, deserialization warnings)
- `UC_MQTT_info.log` — Informational messages (connection events, plugin messages)

Each file is capped at 2 MB; when it is full, it is rotated to `<name>.1` (one backup is kept).

Log files are located in UCCNC's startup folder (same folder as `UCCNC.exe`).

### Common Issues

**"Need to setup Device Name and Connect to MQTT Server first"**
- Enter a machine name on the Connection tab
- Click **Connect** to connect to your broker
- Then click **Enable** to start publishing

**"Connection Lost" and reconnect attempts fail**
- Check that your broker is running and accessible
- Verify the broker address and port
- Check broker logs for authentication or connection errors
- Review `UC_MQTT_error.log` for details
- Note: if the connection drops during a G-code run, the plugin retries every minute until the broker is back; when idle it gives up after 10 attempts

**Sensors not appearing in Home Assistant**
- Ensure you clicked **Publish Discovery** after connecting
- Check that Home Assistant's MQTT integration is enabled and connected to the same broker
- Review Home Assistant's MQTT discovery logs

**Custom LED messages not publishing**
- Ensure the row is enabled (checkbox checked)
- Verify a valid LED number is selected (not "LED number" placeholder)
- Check that the message text is not empty
- Verify the LED state matches the trigger (click the trigger button to toggle between ON/OFF)

## MQTT Topic Reference

`<machine>` is the **Machine name** set in the plugin (default `UCCNC`).

### State Topics (Published)

State topics are published every update interval (set in the plugin, in seconds) at the QoS chosen in the plugin, not retained.

| Topic | Payload Values | Enabled by |
|-------|----------------|------------|
| `<machine>/estop_status/state` | `Estop`, `Cleared` | *Estop/Reset* checkbox |
| `<machine>/limit_status/state` | `Hard Limit`, `Soft Limit`, `Cleared` | *Limit Switch Hit* checkbox |
| `<machine>/run_status/state` | `Running`, `Idle` | *Finished (Cycle done)* checkbox |
| `<machine>/spindle_status/state` | `Running`, `Idle` | *Spindle on/off* checkbox |
| `<machine>/current_line/state` | Current G-code line number | Always |
| `<machine>/percent_complete/state` | Percent of job complete (2 decimals), or `NA` when not running | Always |
| `<machine>/run_time/state` | Job run time as shown on the UCCNC job status page | Always |
| `<machine>/ledN_state/state` | User-configured message when LED N reaches its trigger state | *User Selected UCCNC LED N* checkboxes (N = 1-5) |

### Home Assistant Discovery Topics

Each sensor is announced as a retained `sensor` (QoS 1) on:
```
homeassistant/sensor/<machine>/<entity>/config
```

### Other Topics

- **Dust Collector** — Publishes `ON`/`OFF` commands to your configured topic (e.g., `DustCollector`) when a G-code run starts/finishes
- **Test Topics** — Any topic you enter on the Test tab

## Settings Persistence

All settings are saved to:
- `plugins\UC MQTT.xml` — Plugin UI settings (broker, topics, event selections, messages)
- Windows User Settings — Machine name, broker, port, auto-connect, auto-enable, dust collector settings, MQTT credentials (password stored encrypted)

Click **Save Settings** on the Message Setup tab to save all settings manually. Settings are also saved automatically when you close the plugin.

## License

MIT License. See [LICENSE](LICENSE) for details.

## Support

For issues, questions, or contributions, please visit the [project repository](https://github.com/yourusername/UC_MQTT).