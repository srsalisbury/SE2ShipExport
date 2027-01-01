using System.IO;

// Repacks a full-detail .glb for a website without lowering its detail (see GlbRepacker).
// Usage: repack-web <in.glb> [out folder] [--quality N]

string? input = null, output = null;
int quality = 92;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--quality" && i + 1 < args.Length && int.TryParse(args[i + 1], out int chosen))
    {
        quality = Math.Clamp(chosen, 50, 100);
        i++;
    }
    else if (input == null)
        input = args[i];
    else
        output = args[i];
}
if (!File.Exists(input))
    return Fail("usage: repack-web <in.glb> [out folder] [--quality N]");
input = Path.GetFullPath(input);
output = Path.GetFullPath(output ?? Path.ChangeExtension(input, null) + "_site");

try
{
    Console.WriteLine(new GlbRepacker(input, quality).WriteTo(output));
    return 0;
}
catch (InvalidDataException problem)
{
    return Fail(problem.Message);
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}
