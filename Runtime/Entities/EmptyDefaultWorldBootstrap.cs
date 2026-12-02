using Unity.Entities;

namespace AK.Entities
{
	/// <summary>
	/// Derive a sealed, empty class from this in the game to keep Entities from building its
	/// automatic default world, for games whose worlds are made by <see cref="EntityWorldHost"/>:
	/// <c>public sealed class GameBootstrap : EmptyDefaultWorldBootstrap { }</c>. It is abstract so
	/// that installing UGFW changes nothing until a game opts in.
	///
	/// What Entities 1.5 does: at <c>BeforeSceneLoad</c> (unless the scripting define
	/// <c>UNITY_DISABLE_AUTOMATIC_SYSTEM_BOOTSTRAP_RUNTIME_WORLD</c> is set) it registers its
	/// shutdown hook, which destroys every world when Play Mode exits or the domain unloads, starts
	/// the Entities profiler and journaling, then asks the most-derived non-abstract
	/// <see cref="ICustomBootstrap"/> outside <c>[DisableBootstrapOverrides]</c>. On <c>false</c> it
	/// builds "Default World" with every default system and appends it to the player loop. On
	/// <c>true</c> it builds nothing, but in the Editor and development builds it asserts that
	/// <see cref="World.DefaultGameObjectInjectionWorld"/> is set, and logs an assertion failure on
	/// every start if it isn't. So this bootstrap returns true after setting that property to an
	/// empty world: no systems, not in the player loop, its only cost a few kilobytes. Hybrid code
	/// that runs outside a run finds that empty world rather than null.
	///
	/// The Editor doesn't need the runtime default world. Outside Play Mode Entities builds its own
	/// "Editor World" for SubScene baking and the Entities windows, without asking any bootstrap,
	/// and destroys it when entering Play Mode. In Play Mode the Entities windows list every world,
	/// the run's included.
	///
	/// The alternative is that scripting define: no bootstrap runs, no default world exists, and
	/// Entities' shutdown hook isn't registered for Play Mode, so a world a run failed to dispose
	/// outlives Play Mode when domain reload is off. This bootstrap keeps that hook.
	/// </summary>
	public abstract class EmptyDefaultWorldBootstrap : ICustomBootstrap
	{
		/// <summary>
		/// Called by Entities before the first scene loads. Sets
		/// <see cref="World.DefaultGameObjectInjectionWorld"/> to a new empty world named
		/// <paramref name="defaultWorldName"/> and returns true, so no default systems are created.
		/// </summary>
		public virtual bool Initialize(string defaultWorldName)
		{
			World.DefaultGameObjectInjectionWorld = new World(defaultWorldName, WorldFlags.Game);
			return true;
		}
	}
}
