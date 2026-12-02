using System;
using AK.Core;

namespace AK.Entities
{
	/// <summary>
	/// The blittable form of a <see cref="Uid"/>, for components, Burst jobs and native containers.
	/// A <see cref="Uid"/> carries its string form and parses it lazily, so it can't live in
	/// unmanaged memory; this is the same 128-bit value as its two halves and nothing else.
	///
	/// Equality, <see cref="IsNone"/> and <see cref="GetHashCode"/> are Burst-compatible and
	/// allocation-free. The hash is computed exactly as <see cref="Uid.GetHashCode"/> computes it,
	/// so a key and its Uid land in the same bucket of any hash map on either side.
	/// <see cref="From"/>, <see cref="ToUid"/> and <see cref="ToString"/> are managed-only.
	/// Immutable, so safe to share between threads.
	/// </summary>
	public readonly struct UidKey : IEquatable<UidKey>
	{
		/// <summary>The most significant 64 bits, as <see cref="Uid.Hi"/>.</summary>
		public readonly ulong Hi;

		/// <summary>The least significant 64 bits, as <see cref="Uid.Lo"/>.</summary>
		public readonly ulong Lo;

		/// <summary>The key with these halves; <c>new UidKey(uid.Hi, uid.Lo)</c> equals <c>From(uid)</c>.</summary>
		public UidKey(ulong hi, ulong lo)
		{
			Hi = hi;
			Lo = lo;
		}

		/// <summary>The zero key, the mirror of <see cref="Uid.None"/>.</summary>
		public static UidKey None => default;

		/// <summary>True for the zero key, as <see cref="Uid.IsNone"/> is for the zero Uid.</summary>
		public bool IsNone => (Hi | Lo) == 0;

		/// <summary>The key holding <paramref name="uid"/>'s value. Managed-only: it parses the Uid's text if it hasn't been yet.</summary>
		public static UidKey From(Uid uid) => new(uid.Hi, uid.Lo);

		/// <summary>The Uid with this value. Managed-only; it does not allocate until the Uid is formatted.</summary>
		public Uid ToUid() => Uid.FromParts(Hi, Lo);

		/// <summary>Whether both halves are equal.</summary>
		public bool Equals(UidKey other) => Hi == other.Hi && Lo == other.Lo;

		/// <summary>Whether <paramref name="obj"/> is a key with the same value. Boxes; not for Burst.</summary>
		public override bool Equals(object obj) => obj is UidKey other && Equals(other);

		/// <summary>The same hash as <see cref="Uid.GetHashCode"/> for the same value.</summary>
		public override int GetHashCode()
		{
			ulong x = Hi ^ (Lo * 0x9E3779B97F4A7C15UL);
			x ^= x >> 32;
			return (int)x;
		}

		/// <summary>Value equality.</summary>
		public static bool operator ==(UidKey a, UidKey b) => a.Equals(b);

		/// <summary>Value inequality.</summary>
		public static bool operator !=(UidKey a, UidKey b) => !a.Equals(b);

		/// <summary>The Uid's canonical text: 32 lowercase hex characters. Allocates; managed-only.</summary>
		public override string ToString() => ToUid().ToString();
	}
}
