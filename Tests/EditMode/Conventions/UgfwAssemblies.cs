using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace AK.Tests.Conventions
{
	/// <summary>
	/// The UGFW assemblies loaded in the editor, the ones the convention tests check: every AK
	/// assembly but the tests and the examples.
	/// </summary>
	internal static class UgfwAssemblies
	{
		/// <summary>The assemblies UGFW compiles in every project, with or without optional packages.</summary>
		internal static readonly string[] AlwaysCompiled =
		{
			"AK.Kernel",
			"AK.Core",
			"AK.Jobs",
			"AK.CoreDomain",
			"AK.Services",
			"AK.UISystem",
			"AK.Tutorials",
			"AK.Content",
			"AK.Editor",
			"AK.Core.UID.Editor",
			"AK.Tutorials.Editor",
			"AK.UISystem.Editor",
		};

		internal static bool IsUgfw(Assembly assembly) => IsUgfw(assembly.GetName().Name);

		internal static bool IsUgfw(string assemblyName)
		{
			return IsWithin(assemblyName, "AK") && !IsWithin(assemblyName, "AK.Tests") && !IsWithin(assemblyName, "AK.Examples");
		}

		internal static List<Assembly> Loaded()
		{
			var result = new List<Assembly>();
			foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
			{
				if (!assembly.IsDynamic && IsUgfw(assembly))
				{
					result.Add(assembly);
				}
			}

			return result;
		}

		// Unity's DOTS code generators add these to every assembly with ECS systems or Burst jobs: the Entities source
		// generator's type registry, in a namespace of its own, and the Entities and Collections IL post-processors'
		// registration classes, internal and in the global namespace under a hashed name. They carry no attribute in
		// common, so they are known by the names their generators give them.
		private const string EntitiesRegistryNamespace = "Unity.Entities.CodeGeneratedRegistry";

		private static readonly string[] PostProcessorOutputPrefixes =
		{
			"__UnmanagedPostProcessorOutput__",
			"__JobReflectionRegistrationOutput__",
		};

		/// <summary>The top-level types written in <paramref name="assembly"/>; the ones the compiler and Unity's code generators add are left out.</summary>
		internal static IEnumerable<Type> WrittenTypes(Assembly assembly)
		{
			foreach (Type type in assembly.GetTypes())
			{
				if (!type.IsNested && !type.IsDefined(typeof(CompilerGeneratedAttribute), false) && !IsDotsGenerated(type))
				{
					yield return type;
				}
			}
		}

		private static bool IsDotsGenerated(Type type)
		{
			if (type.Namespace == EntitiesRegistryNamespace)
			{
				return true;
			}

			if (type.Namespace != null || type.IsPublic)
			{
				return false;
			}

			foreach (string prefix in PostProcessorOutputPrefixes)
			{
				if (type.Name.StartsWith(prefix, StringComparison.Ordinal))
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>Whether the dotted <paramref name="name"/> is <paramref name="root"/> or a name inside it.</summary>
		internal static bool IsWithin(string name, string root)
		{
			if (name == null || !name.StartsWith(root, StringComparison.Ordinal))
			{
				return false;
			}

			return name.Length == root.Length || name[root.Length] == '.';
		}
	}
}
