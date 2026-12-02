using System.Runtime.CompilerServices;
using UnityEngine.Scripting;

[assembly: InternalsVisibleTo("AK.Entities.Animation.Editor")]
[assembly: InternalsVisibleTo("AK.Tests.Entities.Animation")]

// The module's systems are found by Entities' reflection, not by a call from game code, so an IL2CPP build must not
// drop the assembly when a game happens to reference none of its types directly.
[assembly: AlwaysLinkAssembly]
