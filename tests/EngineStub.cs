using System;
using System.Threading;

internal static class EngineStub
{
    static void Main(string[] args)
    {
        foreach (var argument in args) Console.WriteLine(argument);
        Console.Out.Flush();
        Thread.Sleep(30000);
    }
}
