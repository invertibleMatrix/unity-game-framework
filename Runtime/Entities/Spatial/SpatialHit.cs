using System;
using Unity.Mathematics;

namespace AK.Entities.Spatial
{
	/// <summary>
	/// One agent found by a <see cref="SpatialHashView"/> query. A blittable value, safe in Burst.
	///
	/// <see cref="Agent"/> is the agent's index in the positions array the hash was built from.
	/// <see cref="DistanceSq"/> is the squared distance from the query centre, or from the segment
	/// for segment queries. <see cref="Fraction"/> is 0 for radius queries; for segment queries it is
	/// where along the segment (0 at its start, 1 at its end) the swept circle first touches the
	/// agent, so sorting hits by it gives the order a bullet meets them.
	/// </summary>
	public readonly struct SpatialHit : IComparable<SpatialHit>
	{
		/// <summary>Index of the agent in the positions the hash was built from.</summary>
		public readonly int Agent;

		/// <summary>The agent's world (x, z) at build time.</summary>
		public readonly float2 Position;

		/// <summary>Squared distance in metres² from the query centre or segment.</summary>
		public readonly float DistanceSq;

		/// <summary>Entry point along a segment query, 0 to 1; 0 for radius queries.</summary>
		public readonly float Fraction;

		/// <summary>A hit with these values.</summary>
		public SpatialHit(int agent, float2 position, float distanceSq, float fraction)
		{
			Agent      = agent;
			Position   = position;
			DistanceSq = distanceSq;
			Fraction   = fraction;
		}

		/// <summary>
		/// Orders by <see cref="Fraction"/>, then <see cref="DistanceSq"/>, then <see cref="Agent"/>:
		/// segment hits in the order they are met, radius hits nearest first, ties deterministic.
		/// </summary>
		public int CompareTo(SpatialHit other)
		{
			if (Fraction != other.Fraction) return Fraction < other.Fraction ? -1 : 1;
			if (DistanceSq != other.DistanceSq) return DistanceSq < other.DistanceSq ? -1 : 1;
			return Agent.CompareTo(other.Agent);
		}
	}
}
