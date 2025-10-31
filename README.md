# Simagic Input API - WebSocket Server

A C# console application that reads input from racing wheel controllers (Simagic, Logitech, Thrustmaster, etc.) and keyboard, then broadcasts the data via WebSocket for client applications.

## Features

- **Multiple Input Sources**: Supports Simagic, Logitech, Thrustmaster, and other DirectInput-compatible racing wheels
- **Keyboard Mode**: Test without hardware using keyboard controls (WASD)
- **WebSocket Server**: Real-time input broadcasting on `ws://localhost:8080/`
- **Static File Server**: Built-in web server hosting the HTML client on `http://localhost:8080/`
- **Configurable Damping**: Smooth acceleration/braking curves
- **Force Feedback Support**: Basic FFB effect framework (device-dependent)

## Usage

### Basic Commands

```powershell
# List all available devices and exit
dotnet run --list-devices

# Run with Simagic devices (default)
dotnet run

# Run with keyboard input
dotnet run keyboard

# Enable gradual damping
dotnet run keyboard --damping

# Use Logitech devices
dotnet run --device=logitech

# Use Thrustmaster devices
dotnet run --device=thrustmaster

# Enable force feedback (experimental)
dotnet run --ffb

# Combine flags
dotnet run keyboard --damping --ffb
```

### Command-Line Flags

| Flag | Description |
|------|-------------|
| `--list-devices` or `--list` | List all available DirectInput devices and exit |
| `keyboard` | Use keyboard input instead of controller |
| `--damping` | Enable gradual acceleration/braking (smooth ramp-up/down) |
| `--device=<name>` | Filter controllers by name (e.g., `logitech`, `thrustmaster`, `simagic`) |
| `--ffb` or `--force-feedback` | Enable force feedback effects (experimental, device-dependent) |

### Keyboard Controls

| Key | Function |
|-----|----------|
| W | Throttle (accelerate) |
| S | Brake |
| A | Steer left |
| D | Steer right |
| Space | Brake (alternative) |
| 1-9 | Wheel buttons 0-8 |

### Controller Support

The application automatically detects DirectInput-compatible devices:
- **Simagic** (default filter)
- **Logitech G29, G920, G923, etc.**
- **Thrustmaster T300, T500, TX, etc.**
- Any other racing wheel with DirectInput support

If no devices match the filter, it will list all available devices and use them instead.

## WebSocket Protocol

The server sends JSON messages at ~20Hz (50ms intervals):

```json
{
  "steering": 32767,
  "throttle": 0,
  "brake": 65535,
  "wheel_buttons": [false, true, false, ...]
}
```

### Value Ranges
- `steering`: 0 (full left) to 65535 (full right), center = 32767
- `throttle`: 0 (released) to 65535 (full throttle)
- `brake`: 0 (released) to 65535 (full brake)
- `wheel_buttons`: Array of boolean values for button states

## Status API

The server provides a JSON status API at `http://localhost:8080/api/status`:

### Request
```bash
curl http://localhost:8080/api/status
```

### Response
```json
{
  "server": {
    "status": "running",
    "websocket_url": "ws://localhost:8080/",
    "http_url": "http://localhost:8080/",
    "uptime": "2025-10-31 12:34:56"
  },
  "settings": {
    "input_mode": "keyboard",
    "device_filter": "simagic",
    "damping_enabled": true,
    "force_feedback_enabled": false
  },
  "available_devices": [
    {
      "name": "Simagic GT1 Wheel",
      "instance_guid": "{12345678-1234-1234-1234-123456789012}",
      "product_guid": "{87654321-4321-4321-4321-210987654321}",
      "type": "Joystick"
    }
  ],
  "connected_devices": [
    {
      "name": "Simagic GT1 Wheel",
      "status": "connected",
      "acquired": true
    }
  ],
  "keyboard_device": {
    "name": "Keyboard",
    "status": "connected",
    "acquired": true
  }
}
```

This API is useful for:
- Checking server configuration remotely
- Displaying device status in custom UIs
- Monitoring connected hardware
- Debugging connection issues

## Client Example

Open `http://localhost:8080/` in a web browser to see the HTML client that displays real-time input data.

### JavaScript Client Example

```javascript
const ws = new WebSocket('ws://localhost:8080/');

ws.onmessage = (event) => {
  const data = JSON.parse(event.data);
  console.log('Steering:', data.steering);
  console.log('Throttle:', data.throttle);
  console.log('Brake:', data.brake);
  console.log('Buttons:', data.wheel_buttons);
};
```

## Features in Detail

### Damping Mode

When `--damping` is enabled:
- Throttle/brake gradually increase from 0 to 65535 over ~1.6 seconds when held
- Steering smoothly transitions instead of instant jumps
- Steering auto-centers when released
- More realistic racing game feel

Without damping:
- Instant response (on/off behavior)
- Suitable for testing and debugging

### Force Feedback (Experimental)

The `--ffb` flag attempts to enable force feedback effects:
- Sets up the device for exclusive FFB control
- Basic framework for engine vibration simulation
- **Note**: Full FFB implementation is device-specific and complex
- May not work on all wheels or require additional configuration

### Device Auto-Detection

If the specified device filter doesn't match any controllers:
1. The app lists all available DirectInput joystick devices
2. Automatically uses all found devices
3. Allows testing with any hardware

## Requirements

- .NET 8.0 or 9.0 SDK
- Windows OS (DirectInput is Windows-only)
- SharpDX.DirectInput library (auto-installed via NuGet)

## Building

```powershell
dotnet build SimagicInputApi.csproj
```

## Running

```powershell
dotnet run [arguments]
```

## Architecture

- **DirectInput**: Hardware communication via SharpDX
- **HttpListener**: Dual-purpose WebSocket + HTTP server
- **Async/Await**: Non-blocking I/O for multiple clients
- **Real-time Polling**: 50ms update cycle (20Hz)

## Troubleshooting

### List available devices
```powershell
dotnet run --list-devices
```
This will show all DirectInput joystick/wheel devices connected to your system with their names and GUIDs.

### No devices found
- Check that your wheel is connected and recognized by Windows
- Try without device filter: `dotnet run` (will list all devices)
- Ensure drivers are installed for your hardware
- Use `--list-devices` to see what's detected

### Force feedback not working
- FFB requires exclusive device access (may conflict with other apps)
- Not all wheels support DirectInput FFB
- Some wheels require vendor-specific SDKs

### Keyboard input not detected
- Make sure the console window has focus
- Run with `keyboard` argument: `dotnet run keyboard`
- Check that DirectInput can access keyboard (admin rights may be needed)

## License

This is a proof-of-concept (POC) project for input abstraction and WebSocket broadcasting.

## Future Improvements

- [ ] UDP broadcasting as alternative to WebSocket
- [ ] Recording and playback of input sessions
- [ ] Advanced FFB effects (spring, damper, friction)
- [ ] Configuration file for button mapping
- [ ] Multi-client synchronization
- [ ] REST API for device enumeration
