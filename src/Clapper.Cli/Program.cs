namespace Clapper.Cli;

/// <summary>Entry point: `clapper` on the command line.</summary>
public static class Program
{
    public static int Main(string[] args) => CliApp.Run(args, Console.Out, Console.Error);
}
