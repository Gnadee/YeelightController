using FakeBulb;

// Usage: FakeBulb [port] [name] [model]     model: color (default), stripe or mono
int port = args.Length > 0 ? int.Parse(args[0]) : 55443;
string name = args.Length > 1 ? args[1] : "Fake bulb";
string model = args.Length > 2 ? args[2] : "color";

await using var bulb = new FakeBulbServer(port, model, name, $"0x{port:x16}");
Console.WriteLine($"{name} ({model}) is listening on {bulb.EndPoint}. Press Ctrl+C to stop.");

int printed = 0;
while (true)
{
    await Task.Delay(100);
    foreach (var command in bulb.Commands.Skip(printed))
    {
        Console.WriteLine($"{command.Timestamp} {command.Method} {string.Join(", ", command.Parameters)}");
        printed++;
    }
}
