using Bpsim.Parts.Gameplay;
using Unity.Entities;

namespace Bpsim.Parts.Simulation
{
	/// <summary>
	/// 在物理步结束后的 <see cref="PartSimulationSystemGroup"/> 中驱动自定义 Mod 部件的物理同步回调
	/// （<see cref="PartBehavior.OnPhysicsStep"/>）。此时 <c>CompleteAllTrackedJobs</c> 已执行，
	/// 可以安全读写 <c>PhysicsJoint</c> / <c>PhysicsVelocity</c> / <c>LocalTransform</c> / <c>PostTransformScale</c>。
	/// </summary>
	[UpdateInGroup(typeof(PartSimulationSystemGroup))]
	[UpdateBefore(typeof(PartPowerSystem))]
	internal partial class ModPartSimulationSystem : SystemBase
	{
		protected override void OnUpdate()
		{
			PartManager manager = PartManager.Instance;
			if (manager == null || !manager.IsSimulating)
			{
				return;
			}
			PartGameplayManager gameplay = PartGameplayManager.Instance;
			if (gameplay == null || !gameplay.IsRunning)
			{
				return;
			}
			gameplay.TickAfterPhysics(World.Time.DeltaTime);
		}
	}
}
