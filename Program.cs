using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using SharpDX.DirectInput;

class Program
{
    static int currentThrottle = 0;
    static int currentBrake = 0;
    static int currentSteering = 32767;
    static bool enableDamping = false;
    static bool enableForceFeedback = false;
    static string deviceFilter = "simagic";

    static async Task Main(string[] args)
    {
        bool useKeyboard = false;
        bool listDevices = false;
        
        // Parse command-line arguments
        foreach (var arg in args)
        {
            if (arg.ToLower() == "keyboard") useKeyboard = true;
            if (arg.ToLower() == "--damping") enableDamping = true;
            if (arg.ToLower() == "--ffb" || arg.ToLower() == "--force-feedback") enableForceFeedback = true;
            if (arg.ToLower() == "--list-devices" || arg.ToLower() == "--list") listDevices = true;
            if (arg.ToLower().StartsWith("--device="))
            {
                deviceFilter = arg.Substring(9).ToLower();
            }
        }

        var directInput = new DirectInput();

        // Handle list devices flag
        if (listDevices)
        {
            Console.WriteLine("=== Available DirectInput Devices ===\n");
            
            var allDevices = directInput.GetDevices(DeviceType.Joystick, DeviceEnumerationFlags.AllDevices).ToList();
            
            if (allDevices.Count == 0)
            {
                Console.WriteLine("No joystick/wheel devices found.");
            }
            else
            {
                Console.WriteLine($"Found {allDevices.Count} device(s):\n");
                for (int i = 0; i < allDevices.Count; i++)
                {
                    var device = allDevices[i];
                    Console.WriteLine($"[{i + 1}] {device.ProductName}");
                    Console.WriteLine($"    Instance GUID: {device.InstanceGuid}");
                    Console.WriteLine($"    Product GUID:  {device.ProductGuid}");
                    Console.WriteLine($"    Type: {device.Type}");
                    Console.WriteLine();
                }
                
                Console.WriteLine("\nTo use a specific device, run with:");
                Console.WriteLine("  dotnet run --device=<part_of_name>");
                Console.WriteLine("\nExamples:");
                Console.WriteLine("  dotnet run --device=simagic");
                Console.WriteLine("  dotnet run --device=logitech");
                Console.WriteLine("  dotnet run --device=thrustmaster");
            }
            
            return; // Exit after listing devices
        }

        Console.WriteLine($"Starting with input mode: {(useKeyboard ? "Keyboard" : "Controller")}");
        Console.WriteLine($"Device filter: {deviceFilter}");
        Console.WriteLine($"Damping: {(enableDamping ? "Enabled" : "Disabled")}");
        Console.WriteLine($"Force Feedback: {(enableForceFeedback ? "Enabled" : "Disabled")}");

        List<Joystick> joysticks = new();
        Keyboard? keyboard = null;

        if (useKeyboard)
        {
            keyboard = new Keyboard(directInput);
            keyboard.Acquire();
            Console.WriteLine("Keyboard acquired for input.");
        }
        else
        {
            var devices = directInput.GetDevices(DeviceType.Joystick, DeviceEnumerationFlags.AllDevices)
                .Where(d => d.ProductName.ToLower().Contains(deviceFilter))
                .ToList();

            if (devices.Count == 0)
            {
                Console.WriteLine($"No devices found with filter '{deviceFilter}'. Listing all joystick devices:");
                var allDevices = directInput.GetDevices(DeviceType.Joystick, DeviceEnumerationFlags.AllDevices);
                foreach (var dev in allDevices)
                {
                    Console.WriteLine($"  - {dev.ProductName}");
                }
                devices = allDevices.ToList();
            }

            joysticks = devices.Select(d => new Joystick(directInput, d.InstanceGuid)).ToList();

            foreach (var js in joysticks)
            {
                js.Acquire();
                
                // Set up force feedback if enabled
                if (enableForceFeedback)
                {
                    try
                    {
                        js.SetCooperativeLevel(IntPtr.Zero, CooperativeLevel.Background | CooperativeLevel.Exclusive);
                        Console.WriteLine($"Force feedback enabled for {js.Properties.ProductName}");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Could not enable force feedback: {ex.Message}");
                    }
                }
            }
            Console.WriteLine($"Acquired {joysticks.Count} controller devices.");
        }

        // WebSocket server
        var listener = new HttpListener();
        listener.Prefixes.Add("http://localhost:8080/");
        listener.Start();
        Console.WriteLine("WebSocket server started on ws://localhost:8080/");
        Console.WriteLine("Static file server started on http://localhost:8080/");
        Console.WriteLine("Status API available at http://localhost:8080/api/status");

        while (true)
        {
            var context = await listener.GetContextAsync();
            if (context.Request.IsWebSocketRequest)
            {
                var wsContext = await context.AcceptWebSocketAsync(null);
                var ws = wsContext.WebSocket;
                _ = HandleClient(ws, joysticks, keyboard, useKeyboard);
            }
            else if (context.Request.HttpMethod == "GET")
            {
                // Check if it's an API request
                if (context.Request.Url?.LocalPath == "/api/status")
                {
                    await ServeStatusApi(context, directInput, joysticks, keyboard, useKeyboard);
                }
                else
                {
                    await ServeFile(context);
                }
            }
            else
            {
                context.Response.StatusCode = 400;
                context.Response.Close();
            }
        }
    }

    static async Task HandleClient(WebSocket ws, List<Joystick> joysticks, Keyboard? keyboard, bool useKeyboard)
    {
        while (ws.State == WebSocketState.Open)
        {
            var inputs = new Dictionary<string, object>();
            if (useKeyboard && keyboard != null)
            {
                keyboard.Poll();
                var state = keyboard.GetCurrentState();
                // Map keys: W throttle up, S down, A steer left, D right, Space/S brake
                // Damping: gradually increase/decrease values
                int increment = enableDamping ? 2000 : 65535; // instant if damping disabled
                int decrement = enableDamping ? increment / 3 : 65535; // 3x slower decrement

                if (state.IsPressed(Key.W))
                {
                    currentThrottle = Math.Min(65535, currentThrottle + increment);
                }
                else
                {
                    currentThrottle = enableDamping ? Math.Max(0, currentThrottle - decrement) : 0;
                }

                if (state.IsPressed(Key.A))
                {
                    currentSteering = Math.Max(0, currentSteering - (enableDamping ? increment : 10000));
                }
                else if (state.IsPressed(Key.D))
                {
                    currentSteering = Math.Min(65535, currentSteering + (enableDamping ? increment : 10000));
                }
                else if (enableDamping)
                {
                    // Center steering when damping enabled
                    if (currentSteering < 32767)
                        currentSteering = Math.Min(32767, currentSteering + decrement);
                    else if (currentSteering > 32767)
                        currentSteering = Math.Max(32767, currentSteering - decrement);
                }
                else
                {
                    currentSteering = 32767; // instant center
                }

                if (state.IsPressed(Key.Space) || state.IsPressed(Key.S))
                {
                    currentBrake = Math.Min(65535, currentBrake + increment);
                }
                else
                {
                    currentBrake = enableDamping ? Math.Max(0, currentBrake - decrement) : 0;
                }

                inputs["steering"] = currentSteering;
                inputs["throttle"] = currentThrottle;
                inputs["brake"] = currentBrake;

                bool[] buttons = new bool[10];
                if (state.IsPressed(Key.D1)) buttons[0] = true;
                if (state.IsPressed(Key.D2)) buttons[1] = true;
                if (state.IsPressed(Key.D3)) buttons[2] = true;
                if (state.IsPressed(Key.D4)) buttons[3] = true;
                if (state.IsPressed(Key.D5)) buttons[4] = true;
                if (state.IsPressed(Key.D6)) buttons[5] = true;
                if (state.IsPressed(Key.D7)) buttons[6] = true;
                if (state.IsPressed(Key.D8)) buttons[7] = true;
                if (state.IsPressed(Key.D9)) buttons[8] = true;
                inputs["wheel_buttons"] = buttons;

                Console.WriteLine($"Keyboard - Steering: {inputs["steering"]}, Throttle: {inputs["throttle"]}, Brake: {inputs["brake"]}, Buttons: {string.Join(",", buttons)}");
            }
            else
            {
                foreach (var js in joysticks)
                {
                    js.Poll();
                    var state = js.GetCurrentState();
                    var name = js.Properties.ProductName;
                    if (name.ToLower().Contains("wheel"))
                    {
                        // Steering: NO damping, instant response
                        inputs["steering"] = state.X;
                        inputs["wheel_buttons"] = state.Buttons.Select(b => b).ToArray();
                        Console.WriteLine($"Wheel - Steering: {state.X}, Buttons: {string.Join(",", state.Buttons)}");
                        
                        // Apply force feedback effect if enabled
                        if (enableForceFeedback)
                        {
                            ApplyEngineVibration(js, (int)inputs["throttle"]);
                        }
                    }
                    else if (name.ToLower().Contains("pedal"))
                    {
                        // Throttle and Brake: Apply damping if enabled
                        int targetThrottle = state.Y;
                        int targetBrake = state.X;
                        
                        if (enableDamping)
                        {
                            int increment = 2000;
                            int decrement = increment / 3; // 3x slower decrement
                            
                            // Smooth throttle towards target
                            if (currentThrottle < targetThrottle)
                            {
                                currentThrottle = Math.Min(targetThrottle, currentThrottle + increment);
                            }
                            else if (currentThrottle > targetThrottle)
                            {
                                currentThrottle = Math.Max(targetThrottle, currentThrottle - decrement);
                            }
                            
                            // Smooth brake towards target
                            if (currentBrake < targetBrake)
                            {
                                currentBrake = Math.Min(targetBrake, currentBrake + increment);
                            }
                            else if (currentBrake > targetBrake)
                            {
                                currentBrake = Math.Max(targetBrake, currentBrake - decrement);
                            }
                        }
                        else
                        {
                            currentThrottle = targetThrottle;
                            currentBrake = targetBrake;
                        }
                        
                        inputs["throttle"] = currentThrottle;
                        inputs["brake"] = currentBrake;
                        Console.WriteLine($"Pedal - Throttle: {currentThrottle}, Brake: {currentBrake}");
                    }
                }
            }
            var json = JsonSerializer.Serialize(inputs);
            var data = Encoding.UTF8.GetBytes(json);
            await ws.SendAsync(data, WebSocketMessageType.Text, true, CancellationToken.None);
            await Task.Delay(20); // 50Hz
        }
    }

    static async Task ServeFile(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;

        string filePath = request.Url.LocalPath.TrimStart('/');
        if (string.IsNullOrEmpty(filePath)) filePath = "index.html";

        string fullPath = Path.Combine("client-example", filePath);
        if (!File.Exists(fullPath))
        {
            response.StatusCode = 404;
            response.Close();
            return;
        }

        string contentType = GetContentType(fullPath);
        response.ContentType = contentType;

        using (var fileStream = File.OpenRead(fullPath))
        {
            await fileStream.CopyToAsync(response.OutputStream);
        }
        response.Close();
    }

    static async Task ServeStatusApi(HttpListenerContext context, DirectInput directInput, List<Joystick> connectedJoysticks, Keyboard? keyboard, bool useKeyboard)
    {
        var response = context.Response;
        response.ContentType = "application/json";
        response.Headers.Add("Access-Control-Allow-Origin", "*");

        // Get all available devices
        var allDevices = directInput.GetDevices(DeviceType.Joystick, DeviceEnumerationFlags.AllDevices).ToList();
        
        var statusData = new
        {
            server = new
            {
                status = "running",
                websocket_url = "ws://localhost:8080/",
                http_url = "http://localhost:8080/",
                uptime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            },
            settings = new
            {
                input_mode = useKeyboard ? "keyboard" : "controller",
                device_filter = deviceFilter,
                damping_enabled = enableDamping,
                force_feedback_enabled = enableForceFeedback
            },
            available_devices = allDevices.Select(d => new
            {
                name = d.ProductName,
                instance_guid = d.InstanceGuid.ToString(),
                product_guid = d.ProductGuid.ToString(),
                type = d.Type.ToString()
            }).ToArray(),
            connected_devices = connectedJoysticks.Select(js => new
            {
                name = js.Properties.ProductName,
                status = "connected",
                acquired = true
            }).ToArray(),
            keyboard_device = keyboard != null ? new
            {
                name = "Keyboard",
                status = "connected",
                acquired = true
            } : null
        };

        var json = JsonSerializer.Serialize(statusData, new JsonSerializerOptions { WriteIndented = true });
        var data = Encoding.UTF8.GetBytes(json);
        
        await response.OutputStream.WriteAsync(data);
        response.Close();
    }

    static string GetContentType(string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLower();
        return ext switch
        {
            ".html" => "text/html",
            ".css" => "text/css",
            ".js" => "application/javascript",
            _ => "text/plain"
        };
    }

    static void ApplyEngineVibration(Joystick joystick, int throttleValue)
    {
        try
        {
            // Create a subtle periodic effect that simulates engine vibration
            // Intensity increases with throttle
            var effects = joystick.GetEffects();
            
            if (effects.Count() == 0)
            {
                // Device doesn't support force feedback
                return;
            }

            // Simple constant force proportional to throttle
            // In a real implementation, you'd create a PeriodicForce effect
            // This is a basic example - actual FFB implementation is complex
            int magnitude = (throttleValue * 200) / 65535; // Scale to 0-200
            
            // Note: Full FFB implementation requires creating Effect objects
            // with EffectParameters, which is device-specific and complex
            // This is a placeholder for the concept
        }
        catch (Exception ex)
        {
            // FFB may not be supported or device may not allow it
            Console.WriteLine($"FFB error: {ex.Message}");
        }
    }
}
