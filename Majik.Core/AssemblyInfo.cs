using System.Runtime.CompilerServices;

// Friend assemblies that participate in the engine's internal contract.
// Treat as an explicit allow-list — additions should be justified by need
// for internal access (setters, helpers) that the public surface omits
// intentionally.
[assembly: InternalsVisibleTo("Majik.Core.Api")]
[assembly: InternalsVisibleTo("Majik.Core.Api.Tests")]
[assembly: InternalsVisibleTo("Majik.Core.Tests")]
[assembly: InternalsVisibleTo("Majik.Console")]
// The test harness reads a card's last known information (#4576).
[assembly: InternalsVisibleTo("Majik.TestSupport")]
// The invariant checker (#4465) reads which card a back-face object stands for.
[assembly: InternalsVisibleTo("Majik.Bot.Tests")]
[assembly: InternalsVisibleTo("Majik.Bot.Tests.Integration")]
// Which agent a server game seats, under the channel's own wrapper (#4610).
[assembly: InternalsVisibleTo("Majik.Server.Tests")]
