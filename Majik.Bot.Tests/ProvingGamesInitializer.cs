using System.Runtime.CompilerServices;

/// <summary>#4884: the games of this test project play cards that are not proved yet (<see cref="Majik.TestSupport.ProvingGames"/>).</summary>
internal static class ProvingGamesInitializer
{
#pragma warning disable CA2255 // a test assembly: the initializer is the point
    [ModuleInitializer]
    internal static void Initialize() => Majik.TestSupport.ProvingGames.ByDefault();
#pragma warning restore CA2255
}
