using System;
using System.Collections.Generic;
using AK.Entities;
using NUnit.Framework;
using Unity.Entities;
using Unity.Transforms;
using UnityEngine.LowLevel;

// Entities picks the most-derived bootstrap it can find in any loaded assembly; the test one
// below must never replace a game's when the Editor enters Play Mode with the tests loaded.
[assembly: DisableBootstrapOverrides]

namespace AK.Tests.Entities
{
	public class EntityWorldHostTests
	{
		private const string RunName = "AK.Tests.Run";

		// ---------------------------------------------------------------- lifetime

		[Test]
		public void Host_CreatedUpdatedAndDisposed_LeavesNoWorldOrPlayerLoopEntryBehind()
		{
			List<PlayerLoopSystem.UpdateFunction> before = RootGroupEntries();
			var host = new EntityWorldHost(RunName);
			World world = host.World;
			List<PlayerLoopSystem.UpdateFunction> added;
			try
			{
				Assert.IsTrue(world.IsCreated);
				Assert.AreEqual(RunName, world.Name);
				Assert.AreEqual(WorldFlags.Game, world.Flags);
				Assert.IsTrue(World.All.Contains(world));
				Assert.IsNotNull(world.GetExistingSystemManaged<TransformSystemGroup>(), "the default systems are in");

				Assert.IsTrue(ScriptBehaviourUpdateOrder.IsWorldInCurrentPlayerLoop(world));
				added = Except(RootGroupEntries(), before);
				Assert.AreEqual(3, added.Count, "initialization, simulation and presentation");

				world.Update();
				world.Update();
			}
			finally
			{
				host.Dispose();
			}

			Assert.IsTrue(host.IsDisposed);
			Assert.IsFalse(world.IsCreated);
			Assert.IsFalse(World.All.Contains(world));

			List<PlayerLoopSystem.UpdateFunction> after = RootGroupEntries();
			foreach (PlayerLoopSystem.UpdateFunction entry in added)
			{
				CollectionAssert.DoesNotContain(after, entry, "the world's groups left the player loop");
			}

			CollectionAssert.AreEquivalent(before, after);
		}

		[Test]
		public void Host_UpdatesItsSystems_ThroughTheRootGroups()
		{
			var host = new EntityWorldHost(RunName, extraSystems: new[] { typeof(CountingSystem) }, systemFilter: NoDefaults);
			try
			{
				var counter = host.World.GetExistingSystemManaged<CountingSystem>();
				Assert.IsNotNull(counter, "extra systems are added");

				host.World.Update();
				host.World.Update();
				host.World.Update();

				Assert.AreEqual(3, counter.Updates);
			}
			finally
			{
				host.Dispose();
			}
		}

		[Test]
		public void Host_WithAFilter_LeavesOutTheDefaultSystemsItRejects()
		{
			// Rejecting everything: rejecting a group alone would orphan its systems, with a warning each.
			var asked = new List<Type>();
			var host  = new EntityWorldHost(RunName, systemFilter: type =>
			{
				asked.Add(type);
				return false;
			});
			try
			{
				CollectionAssert.Contains(asked, typeof(TransformSystemGroup), "the filter is asked about the default systems");
				Assert.IsNull(host.World.GetExistingSystemManaged<TransformSystemGroup>());
				Assert.IsNotNull(host.World.GetExistingSystemManaged<SimulationSystemGroup>(), "root groups are always made");
				Assert.IsTrue(ScriptBehaviourUpdateOrder.IsWorldInCurrentPlayerLoop(host.World));
			}
			finally
			{
				host.Dispose();
			}
		}

		[Test]
		public void Host_WithoutAName_Throws()
		{
			Assert.Throws<ArgumentException>(() => new EntityWorldHost(""));
			Assert.Throws<ArgumentException>(() => new EntityWorldHost(null));
		}

		[Test]
		public void Dispose_CalledTwice_DoesNothingTheSecondTime()
		{
			List<PlayerLoopSystem.UpdateFunction> before = RootGroupEntries();
			var host = new EntityWorldHost(RunName, systemFilter: NoDefaults);

			host.Dispose();
			Assert.DoesNotThrow(host.Dispose);

			Assert.IsFalse(host.World.IsCreated);
			CollectionAssert.AreEquivalent(before, RootGroupEntries());
		}

		[Test]
		public void Dispose_AfterSomethingElseDestroyedTheWorld_StillCleansUp()
		{
			var host = new EntityWorldHost(RunName, systemFilter: NoDefaults);

			// What leaving Play Mode does to every world: out of the player loop, then destroyed.
			ScriptBehaviourUpdateOrder.RemoveWorldFromCurrentPlayerLoop(host.World);
			host.World.Dispose();

			Assert.DoesNotThrow(host.Dispose);
			Assert.IsTrue(host.IsDisposed);
		}

		// ---------------------------------------------------------------- injection world

		[Test]
		public void Host_AskedToInject_IsTheInjectionWorldWhileItLives_ThenRestoresThePrevious()
		{
			World original    = World.DefaultGameObjectInjectionWorld;
			var   placeholder = new World("AK.Tests.Placeholder");
			try
			{
				World.DefaultGameObjectInjectionWorld = placeholder;

				var host = new EntityWorldHost(RunName, setAsDefaultInjectionWorld: true, systemFilter: NoDefaults);
				try
				{
					Assert.AreSame(host.World, World.DefaultGameObjectInjectionWorld);
				}
				finally
				{
					host.Dispose();
				}

				Assert.AreSame(placeholder, World.DefaultGameObjectInjectionWorld);
			}
			finally
			{
				World.DefaultGameObjectInjectionWorld = original;
				placeholder.Dispose();
			}
		}

		[Test]
		public void Host_AskedToInject_RestoresNull_WhenThePreviousWorldDiedMeanwhile()
		{
			World original    = World.DefaultGameObjectInjectionWorld;
			var   placeholder = new World("AK.Tests.Placeholder");
			try
			{
				World.DefaultGameObjectInjectionWorld = placeholder;

				var host = new EntityWorldHost(RunName, setAsDefaultInjectionWorld: true, systemFilter: NoDefaults);
				placeholder.Dispose();
				host.Dispose();

				Assert.IsNull(World.DefaultGameObjectInjectionWorld);
			}
			finally
			{
				World.DefaultGameObjectInjectionWorld = original;
				if (placeholder.IsCreated) placeholder.Dispose();
			}
		}

		[Test]
		public void Host_AskedToInject_LeavesAReplacementMadeByOthersAlone()
		{
			World original = World.DefaultGameObjectInjectionWorld;
			var   other    = new World("AK.Tests.Other");
			try
			{
				var host = new EntityWorldHost(RunName, setAsDefaultInjectionWorld: true, systemFilter: NoDefaults);
				World.DefaultGameObjectInjectionWorld = other;
				host.Dispose();

				Assert.AreSame(other, World.DefaultGameObjectInjectionWorld);
			}
			finally
			{
				World.DefaultGameObjectInjectionWorld = original;
				other.Dispose();
			}
		}

		[Test]
		public void Host_NotAskedToInject_NeverTouchesTheInjectionWorld()
		{
			World original = World.DefaultGameObjectInjectionWorld;

			var host = new EntityWorldHost(RunName, systemFilter: NoDefaults);
			try
			{
				Assert.AreSame(original, World.DefaultGameObjectInjectionWorld);
			}
			finally
			{
				host.Dispose();
			}

			Assert.AreSame(original, World.DefaultGameObjectInjectionWorld);
		}

		// ---------------------------------------------------------------- bootstrap

		[Test]
		public void EmptyDefaultWorldBootstrap_ReturnsTrue_WithAnEmptyInjectionWorldOutsideThePlayerLoop()
		{
			World original = World.DefaultGameObjectInjectionWorld;
			List<PlayerLoopSystem.UpdateFunction> before = RootGroupEntries();
			World world = null;
			try
			{
				Assert.IsTrue(new TestBootstrap().Initialize("AK.Tests.Default"));

				world = World.DefaultGameObjectInjectionWorld;
				Assert.IsNotNull(world);
				Assert.AreNotSame(original, world);
				Assert.AreEqual("AK.Tests.Default", world.Name);
				Assert.AreEqual(WorldFlags.Game, world.Flags);
				Assert.AreEqual(0, world.Systems.Count, "no systems");
				Assert.IsFalse(ScriptBehaviourUpdateOrder.IsWorldInCurrentPlayerLoop(world));
				CollectionAssert.AreEquivalent(before, RootGroupEntries());
			}
			finally
			{
				World.DefaultGameObjectInjectionWorld = original;
				if (world != null && world != original && world.IsCreated) world.Dispose();
			}
		}

		// ---------------------------------------------------------------- helpers

		private static bool NoDefaults(Type type) => false;

		// The player loop entries of every world's root system groups, which is how Entities
		// appends a world: one entry per group, its delegate wrapping that group.
		private static List<PlayerLoopSystem.UpdateFunction> RootGroupEntries()
		{
			var entries = new List<PlayerLoopSystem.UpdateFunction>();
			Collect(PlayerLoop.GetCurrentPlayerLoop(), entries);
			return entries;
		}

		private static void Collect(PlayerLoopSystem system, List<PlayerLoopSystem.UpdateFunction> entries)
		{
			if (system.updateDelegate != null && (system.type == typeof(InitializationSystemGroup) || system.type == typeof(SimulationSystemGroup) || system.type == typeof(PresentationSystemGroup)))
			{
				entries.Add(system.updateDelegate);
			}

			if (system.subSystemList == null)
			{
				return;
			}

			foreach (PlayerLoopSystem child in system.subSystemList)
			{
				Collect(child, entries);
			}
		}

		private static List<PlayerLoopSystem.UpdateFunction> Except(List<PlayerLoopSystem.UpdateFunction> entries, List<PlayerLoopSystem.UpdateFunction> removed)
		{
			var result = new List<PlayerLoopSystem.UpdateFunction>();
			foreach (PlayerLoopSystem.UpdateFunction entry in entries)
			{
				if (!removed.Contains(entry))
				{
					result.Add(entry);
				}
			}

			return result;
		}

		private sealed class TestBootstrap : EmptyDefaultWorldBootstrap
		{
		}
	}

	// Counts its updates. Never auto-created, so no other world, the Editor's included, gets one.
	[DisableAutoCreation]
	internal sealed partial class CountingSystem : SystemBase
	{
		public int Updates { get; private set; }

		protected override void OnUpdate()
		{
			Updates++;
		}
	}
}
