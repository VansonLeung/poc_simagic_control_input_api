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

    static async Task Main(string[] args)
    {
        bool useKeyboard = args.Length > 0 && args[0].ToLower() == "keyboard";
        Console.WriteLine($"Starting with input mode: {(useKeyboard ? "Keyboard" : "Simagic")}");

        var directInput = new DirectInput();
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
                .Where(d => d.ProductName.ToLower().Contains("simagic"))
                .ToList();

            joysticks = devices.Select(d => new Joystick(directInput, d.InstanceGuid)).ToList();

            foreach (var js in joysticks)
            {
                js.Acquire();
            }
            Console.WriteLine($"Acquired {joysticks.Count} Simagic devices.");
        }

        // WebSocket server
        var listener = new HttpListener();
        listener.Prefixes.Add("http://localhost:8080/");
        listener.Start();
        Console.WriteLine("WebSocket server started on ws://localhost:8080/");
        Console.WriteLine("Static file server started on http://localhost:8080/");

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
                await ServeFile(context);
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
                int increment = 2000; // adjust for ramp speed

                if (state.IsPressed(Key.W))
                {
                    currentThrottle = Math.Min(65535, currentThrottle + increment);
                }
                else
                {
                    currentThrottle = Math.Max(0, currentThrottle - increment);
                }

                if (state.IsPressed(Key.A))
                {
                    currentSteering = Math.Max(0, currentSteering - increment);
                }
                else if (state.IsPressed(Key.D))
                {
                    currentSteering = Math.Min(65535, currentSteering + increment);
                }
                else
                {
                    // Center steering
                    if (currentSteering < 32767)
                        currentSteering = Math.Min(32767, currentSteering + increment);
                    else if (currentSteering > 32767)
                        currentSteering = Math.Max(32767, currentSteering - increment);
                }

                if (state.IsPressed(Key.Space) || state.IsPressed(Key.S))
                {
                    currentBrake = Math.Min(65535, currentBrake + increment);
                }
                else
                {
                    currentBrake = Math.Max(0, currentBrake - increment);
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
                        inputs["steering"] = state.X;
                        inputs["wheel_buttons"] = state.Buttons.Select(b => b).ToArray();
                        Console.WriteLine($"Wheel - Steering: {state.X}, Buttons: {string.Join(",", state.Buttons)}");
                    }
                    else if (name.ToLower().Contains("pedal"))
                    {
                        inputs["throttle"] = state.Y;
                        inputs["brake"] = state.X;
                        Console.WriteLine($"Pedal - Throttle: {state.Y}, Brake: {state.X}");
                    }
                }
            }
            var json = JsonSerializer.Serialize(inputs);
            var data = Encoding.UTF8.GetBytes(json);
            await ws.SendAsync(data, WebSocketMessageType.Text, true, CancellationToken.None);
            await Task.Delay(50); // 20Hz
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
}
