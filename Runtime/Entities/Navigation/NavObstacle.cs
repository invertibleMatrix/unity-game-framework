using Unity.Mathematics;

namespace AK.Entities.Navigation
{
	/// <summary>
	/// A box that blocks the cells under it, for <see cref="NavGrid.ScheduleBlockObstacles"/>: centre,
	/// half extents and rotation in world space, so both axis-aligned and oriented boxes fit.
	/// A blittable, immutable value.
	/// </summary>
	public readonly struct NavObstacle
	{
		/// <summary>World centre of the box.</summary>
		public readonly float3 Center;

		/// <summary>Half the box's size along its own axes, in metres.</summary>
		public readonly float3 Extents;

		/// <summary>The box's orientation; it need not be normalized.</summary>
		public readonly quaternion Rotation;

		/// <summary>An oriented box.</summary>
		public NavObstacle(float3 center, float3 extents, quaternion rotation)
		{
			Center   = center;
			Extents  = extents;
			Rotation = rotation;
		}

		/// <summary>An axis-aligned box, as from a world-space <c>Bounds</c>.</summary>
		public static NavObstacle Box(float3 center, float3 extents) => new(center, extents, quaternion.identity);
	}
}
