using System.Globalization;
using System.Text;

namespace PatBaumgartner.Clapper.Cli;

/// <summary>Entry point: `clapper` on the command line.</summary>
public static class Program
{
    public static int Main(string[] args)
    {
        // Scripts and agents read this output, so numbers look the same on every machine.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.OutputEncoding = Encoding.UTF8;

        return CliApp.Run(args, Console.Out, Console.Error);
    }
}
