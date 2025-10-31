using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using SharpDX.DirectInput;

class Program
{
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

        while (true)
        {
            var context = await listener.GetContextAsync();
            if (context.Request.IsWebSocketRequest)
            {
                var wsContext = await context.AcceptWebSocketAsync(null);
                var ws = wsContext.WebSocket;
                _ = HandleClient(ws, joysticks, keyboard, useKeyboard);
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
                // Map keys: W throttle up, S down, A steer left, D right, Space brake
                int steering = 32767; // center
                if (state.IsPressed(Key.A)) steering -= 10000;
                if (state.IsPressed(Key.D)) steering += 10000;
                inputs["steering"] = Math.Clamp(steering, 0, 65535);

                int throttle = 0;
                if (state.IsPressed(Key.W)) throttle = 65535;
                inputs["throttle"] = throttle;

                int brake = 0;
                if (state.IsPressed(Key.Space)) brake = 65535;
                inputs["brake"] = brake;

                inputs["wheel_buttons"] = new bool[10]; // dummy

                Console.WriteLine($"Keyboard - Steering: {inputs["steering"]}, Throttle: {inputs["throttle"]}, Brake: {inputs["brake"]}");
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
}
