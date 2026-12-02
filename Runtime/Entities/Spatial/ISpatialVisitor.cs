namespace AK.Entities.Spatial
{
	/// <summary>
	/// Receives the agents a <see cref="SpatialHashView"/> query finds, one call per agent, without
	/// allocating: implement it on a struct and pass the struct by ref, so the call is direct and
	/// Burst inlines it. Called on the thread running the query; the order is deterministic for a
	/// given build (row by row, then by agent index within a cell).
	/// </summary>
	public interface ISpatialVisitor
	{
		/// <summary>Handles one agent. Return false to end the query early.</summary>
		bool Visit(in SpatialHit hit);
	}
}
