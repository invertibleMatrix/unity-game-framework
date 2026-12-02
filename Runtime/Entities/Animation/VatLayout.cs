using System;
using Unity.Mathematics;

namespace AK.Entities.Animation
{
	/// <summary>
	/// Where a vertex's baked pose sits in the position and normal textures. Every frame starts on a row of its own and
	/// takes <see cref="RowsPerFrame"/> rows; inside a frame the vertices run left to right, then on to the next row.
	///
	///   texel(vertex v, frame f) = (v mod Width, f·RowsPerFrame + v div Width)
	///
	/// The frames of all clips are stacked from the top, clip after clip (<see cref="VatClip.FirstFrame"/>), so the
	/// texture is Width × FrameCount·RowsPerFrame. When the vertices fit in one row (the zombies: ~1,200 of them) Width
	/// is the vertex count and nothing is wasted; past the width limit the rows are made as even as they can be, so a
	/// frame wastes less than one row.
	///
	/// The shader never sees this struct: the baker writes each vertex's (column, row in frame, rows per frame) into
	/// texture coordinate <see cref="UvChannel"/>, so the mesh carries its own lookup and cannot disagree with its texture.
	/// </summary>
	public readonly struct VatLayout : IEquatable<VatLayout>
	{
		/// <summary>The mesh UV channel holding each vertex's lookup (Mesh.uv3, TEXCOORD2 in HLSL).</summary>
		public const int UvChannel = 2;

		/// <summary>
		/// The default row width. Columns below 2048 survive a half-precision UV channel exactly, which keeps the lookup
		/// right even if vertex compression packs TEXCOORD2.
		/// </summary>
		public const int DefaultMaxWidth = 2048;

		/// <summary>Vertices per frame: those of every baked renderer, in submesh order.</summary>
		public readonly int VertexCount;

		/// <summary>Texels per row.</summary>
		public readonly int Width;

		/// <summary>Rows each frame takes, at least 1.</summary>
		public readonly int RowsPerFrame;

		/// <summary>Frames of every clip together.</summary>
		public readonly int FrameCount;

		/// <summary>Texture height: <see cref="FrameCount"/> × <see cref="RowsPerFrame"/>.</summary>
		public int Height => FrameCount * RowsPerFrame;

		/// <summary>Builds a layout from its parts as an asset stored them; <see cref="Plan"/> is the one that chooses them.</summary>
		public VatLayout(int vertexCount, int width, int rowsPerFrame, int frameCount)
		{
			VertexCount  = vertexCount;
			Width        = width;
			RowsPerFrame = rowsPerFrame;
			FrameCount   = frameCount;
		}

		/// <summary>
		/// The narrowest layout for <paramref name="vertexCount"/> vertices with rows no wider than
		/// <paramref name="maxWidth"/>: one row when they fit, otherwise ceil(V / maxWidth) rows of even width.
		/// </summary>
		/// <exception cref="ArgumentOutOfRangeException">A count is below 1.</exception>
		public static VatLayout Plan(int vertexCount, int frameCount, int maxWidth = DefaultMaxWidth)
		{
			if (vertexCount < 1) throw new ArgumentOutOfRangeException(nameof(vertexCount), vertexCount, "at least one vertex");
			if (frameCount < 1)  throw new ArgumentOutOfRangeException(nameof(frameCount), frameCount, "at least one frame");
			if (maxWidth < 1)    throw new ArgumentOutOfRangeException(nameof(maxWidth), maxWidth, "at least one texel");

			int rows  = (vertexCount + maxWidth - 1) / maxWidth;
			int width = (vertexCount + rows - 1) / rows;
			return new VatLayout(vertexCount, width, rows, frameCount);
		}

		/// <summary>The texel holding vertex <paramref name="vertex"/> in frame <paramref name="frame"/> (x = column, y = row).</summary>
		public int2 Texel(int vertex, int frame)
		{
			return new int2(vertex % Width, frame * RowsPerFrame + vertex / Width);
		}

		/// <summary>The lookup the baker writes into UV channel <see cref="UvChannel"/>: (column, row in frame, rows per frame).</summary>
		public float3 VertexUv(int vertex)
		{
			return new float3(vertex % Width, vertex / Width, RowsPerFrame);
		}

		/// <inheritdoc/>
		public bool Equals(VatLayout other)
		{
			return VertexCount == other.VertexCount && Width == other.Width && RowsPerFrame == other.RowsPerFrame && FrameCount == other.FrameCount;
		}

		/// <inheritdoc/>
		public override bool Equals(object obj) => obj is VatLayout other && Equals(other);

		/// <inheritdoc/>
		public override int GetHashCode() => (int)math.hash(new int4(VertexCount, Width, RowsPerFrame, FrameCount));

		/// <inheritdoc/>
		public override string ToString() => $"{VertexCount} vertices, {Width}x{Height} ({FrameCount} frames x {RowsPerFrame} row(s))";
	}
}
