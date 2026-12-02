using Unity.Entities;
using UnityEngine;

namespace AK.Entities.Animation
{
	/// <summary>
	/// The time every VAT entity's shader plays against, as a singleton: <c>SystemAPI.GetSingleton&lt;VatClock&gt;().Now</c>
	/// is the <c>now</c> to pass to <see cref="VatPlayback.Play"/>. It is the world's elapsed time, so it follows
	/// Time.timeScale and pauses with the game.
	///
	/// Why not the shader's <c>_Time.y</c>: that is Unity's time since the last scene load, which C# systems cannot read
	/// and which restarts on every load, while the world's time does not. <see cref="VatClockSystem"/> writes this value
	/// and the global shader float <c>_AKVatTime</c> from the same number each frame, before any simulation, so a clip
	/// started in a system this frame starts on the frame it is first drawn.
	/// </summary>
	public struct VatClock : IComponentData
	{
		/// <summary>The clock's time in seconds; float, as the shader reads it.</summary>
		public float Now;
	}

	/// <summary>
	/// Keeps <see cref="VatClock"/> and the shader global <c>_AKVatTime</c> equal to the world's elapsed time. Runs in
	/// the initialization group, right after the world's time advances. One world drives the global: with several
	/// rendering worlds, the last to update wins. Edit-mode (Editor world) previews do not run it, so entities there
	/// show the pose at time 0.
	/// </summary>
	[UpdateInGroup(typeof(InitializationSystemGroup))]
	[UpdateAfter(typeof(UpdateWorldTimeSystem))]
	public partial struct VatClockSystem : ISystem
	{
		/// <summary>The global float AKVat.hlsl reads when DOTS instancing is on.</summary>
		public const string TimeProperty = "_AKVatTime";

		private int _timeId;

		/// <summary>Creates the <see cref="VatClock"/> singleton.</summary>
		public void OnCreate(ref SystemState state)
		{
			_timeId = Shader.PropertyToID(TimeProperty);
			state.EntityManager.CreateSingleton<VatClock>("VatClock");
		}

		/// <summary>Writes this frame's time to the singleton and the shader global. Not Burst: it sets a shader global.</summary>
		public void OnUpdate(ref SystemState state)
		{
			float now = (float)SystemAPI.Time.ElapsedTime;
			SystemAPI.SetSingleton(new VatClock { Now = now });
			Shader.SetGlobalFloat(_timeId, now);
		}
	}
}
