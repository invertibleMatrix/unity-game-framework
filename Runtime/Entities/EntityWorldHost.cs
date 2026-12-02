using System;
using System.Collections.Generic;
using Unity.Entities;

namespace AK.Entities
{
	/// <summary>
	/// One ECS <see cref="World"/> with a lifetime of its own, such as a gameplay run's: the world is
	/// created, filled with the default runtime systems and appended to the player loop by the
	/// constructor, and removed from the loop and destroyed by <see cref="Dispose"/>, with every
	/// entity, chunk and system in it. Nothing survives into the next run's world.
	///
	/// Ownership: the host owns the world. Dispose the host, never the world itself; whoever
	/// creates the host disposes it, once the run is over. <see cref="Dispose"/> is idempotent and
	/// tolerates a world something else has already destroyed (leaving Play Mode does that to every
	/// world when Entities' own bootstrap ran, see <see cref="EmptyDefaultWorldBootstrap"/>).
	///
	/// Systems: <see cref="DefaultWorldInitialization.GetAllSystems"/> with
	/// <see cref="WorldSystemFilterFlags.Default"/>, the set Entities puts in its automatic default
	/// world, so transforms and Entities Graphics rendering run as usual. A filter can leave some of
	/// them out and extra system types (typically ones marked <c>[DisableAutoCreation]</c>) can be added.
	///
	/// The default GameObject injection world: when asked to, the host makes its world
	/// <see cref="World.DefaultGameObjectInjectionWorld"/> for as long as it lives and restores the
	/// previous one on dispose, if that is still alive. Code that has no world of its own reads that
	/// property: hybrid MonoBehaviours reaching <c>World.DefaultGameObjectInjectionWorld.EntityManager</c>,
	/// the Entities Graphics stats overlay, the Entities debugger proxies, and in the Editor the
	/// entity inspector, the systems search, the Entities debug windows and the SubScene inspector.
	/// Without it those find the placeholder world or nothing. Companion GameObjects don't need it:
	/// they belong to whichever world loaded them.
	///
	/// SubScenes load into the worlds that have a SceneSystem when the SubScene component is
	/// enabled. Create the host before the scene holding the SubScene loads, or load it into this
	/// world explicitly with <c>SceneSystem.LoadSceneAsync(host.World.Unmanaged, ...)</c>.
	///
	/// Main thread only. Construction allocates (system creation is managed work); nothing per frame.
	/// </summary>
	public sealed class EntityWorldHost : IDisposable
	{
		private readonly World _world;

		private World _previousInjectionWorld;
		private bool  _injects;
		private bool  _disposed;

		/// <summary>
		/// Creates the world <paramref name="name"/> with <see cref="WorldFlags.Game"/>, adds the default
		/// runtime systems that <paramref name="systemFilter"/> keeps (all when it is null) plus
		/// <paramref name="extraSystems"/>, appends it to the current player loop and, when
		/// <paramref name="setAsDefaultInjectionWorld"/> is true, makes it the default GameObject
		/// injection world. On an exception the half-built world is torn down before it propagates.
		/// </summary>
		public EntityWorldHost(string name, bool setAsDefaultInjectionWorld = false, IEnumerable<Type> extraSystems = null, Func<Type, bool> systemFilter = null)
		{
			if (string.IsNullOrEmpty(name)) throw new ArgumentException("A world needs a name.", nameof(name));

			var systems = new List<Type>();
			foreach (Type type in DefaultWorldInitialization.GetAllSystems(WorldSystemFilterFlags.Default))
			{
				if (systemFilter == null || systemFilter(type))
				{
					systems.Add(type);
				}
			}

			if (extraSystems != null)
			{
				foreach (Type type in extraSystems)
				{
					if (type != null && !systems.Contains(type))
					{
						systems.Add(type);
					}
				}
			}

			_world = new World(name, WorldFlags.Game);
			try
			{
				DefaultWorldInitialization.AddSystemsToRootLevelSystemGroups(_world, systems);

				if (setAsDefaultInjectionWorld)
				{
					_previousInjectionWorld               = World.DefaultGameObjectInjectionWorld;
					World.DefaultGameObjectInjectionWorld = _world;
					_injects                              = true;
				}

				ScriptBehaviourUpdateOrder.AppendWorldToCurrentPlayerLoop(_world);
			}
			catch
			{
				Dispose();
				throw;
			}
		}

		/// <summary>The hosted world. After <see cref="Dispose"/> it is still returned, with <c>IsCreated</c> false.</summary>
		public World World => _world;

		/// <summary>True once <see cref="Dispose"/> has run.</summary>
		public bool IsDisposed => _disposed;

		/// <summary>
		/// Removes the world from the player loop, destroys it, and restores the previous default
		/// injection world if this host had replaced it and the replacement is still in place.
		/// Calling it again does nothing.
		/// </summary>
		public void Dispose()
		{
			if (_disposed)
			{
				return;
			}

			_disposed = true;

			// World.Dispose clears the injection world when it is this one, so look before.
			bool injecting = _injects && World.DefaultGameObjectInjectionWorld == _world;
			try
			{
				if (_world.IsCreated)
				{
					// The player loop finds a world's entries through its live systems, so the
					// removal has to come before the world is destroyed.
					ScriptBehaviourUpdateOrder.RemoveWorldFromCurrentPlayerLoop(_world);
					_world.Dispose();
				}
			}
			finally
			{
				if (injecting)
				{
					World previous = _previousInjectionWorld;
					World.DefaultGameObjectInjectionWorld = previous != null && previous.IsCreated ? previous : null;
				}

				_previousInjectionWorld = null;
			}
		}
	}
}
