using System.Runtime.Loader;
using SE2ShipExport.Bench;

// bench <Game2 folder> <output folder> <small|medium|large> [runs]   exports a made-up ship and prints the times
// bench compare <export folder> <export folder>                      checks that two exports hold the same thing
//
// SE2_NO_GPU=1 turns the graphics card off; SE2_WORKERS=<n> sets the number of worker threads.

if (args is ["compare", var first, var second])
    return ExportComparer.Run(first, second);
if (args.Length < 3)
{
    Console.Error.WriteLine("usage: bench <Game2 folder> <output folder> <small|medium|large> [runs] | bench compare <folder> <folder>");
    return 1;
}

string gameFolder = args[0], outputFolder = args[1], size = args[2];
int runs = args.Length > 3 ? int.Parse(args[3]) : 1;

// The game's DLLs are referenced, not copied: find them in its folder.
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    string dll = Path.Combine(gameFolder, name.Name + ".dll");
    return File.Exists(dll) ? context.LoadFromAssemblyPath(dll) : null;
};

string content = Path.GetFullPath(Path.Combine(gameFolder, "..", "GameData", "Vanilla", "Content"));
ExportTimer.Run(content, outputFolder, size, runs);
return 0;
