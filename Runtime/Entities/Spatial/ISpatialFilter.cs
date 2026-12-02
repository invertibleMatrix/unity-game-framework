namespace AK.Entities.Spatial
{
	/// <summary>
	/// Decides which agents a nearest or first-hit query may return. Implement it on a struct;
	/// it is called only for agents that would improve the current answer, so it may be costly.
	/// </summary>
	public interface ISpatialFilter
	{
		/// <summary>Whether <paramref name="agent"/> (an index into the build's positions) may be returned.</summary>
		bool Accept(int agent);
	}
}
