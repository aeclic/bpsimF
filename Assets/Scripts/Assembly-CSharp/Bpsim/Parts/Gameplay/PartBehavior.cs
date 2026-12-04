using Unity.Entities;
using Unity.Mathematics;

namespace Bpsim.Parts.Gameplay
{
	/// <summary>
	/// Runtime behaviour attached to one simulated part entity.
	/// The original bpsim build shipped a set of empty systems (RocketSystem,
	/// GrapplingHookSystem, PartPowerSystem, ...), so almost every non-propeller
	/// part was inert.  This layer supplies the behaviours that BPSS 901-17.0
	/// implements in BasePart subclasses (GrapplingHook / ExplodingGrapplingHook /
	/// AutoGun / multipart generators / AutoControlLight / DecelerationLight).
	/// </summary>
	public abstract class PartBehavior
	{
		public Entity Part;

		public PartTypeInfo Info;

		public PartGameplayKind Kind;

		public bool Enabled;

		protected PartGameplayManager Manager => PartGameplayManager.Instance;

		protected EntityManager Em => PartGameplayManager.Em;

		/// <summary>Called once right after the manager created the behaviour.</summary>
		public virtual void Init()
		{
		}

		public virtual void Trigger()
		{
		}

		/// <summary>响应指定槽号的触发按钮（默认转发到 <see cref="Trigger"/>）。</summary>
		public virtual void OnTriggerButton(int buttonIndex)
		{
			Trigger();
		}

		/// <summary>响应指定槽号的滑块按钮变更。</summary>
		public virtual void OnSliderChanged(int buttonIndex, float value)
		{
		}

		/// <summary>自定义触发可用性（返回 false 时按钮隐藏）。</summary>
		public virtual bool CanTrigger()
		{
			return true;
		}

		/// <summary>返回指定按钮槽号的启用/高亮状态（默认返回 <see cref="Enabled"/>）。</summary>
		public virtual bool IsButtonEnabled(int buttonIndex)
		{
			return Enabled;
		}

		public virtual void Tick(float deltaTime)
		{
		}

		/// <summary>
		/// 在 <c>PartSimulationSystemGroup</c>（物理步之后、Job 已完成）执行的物理同步回调。
		/// 适合更新 <c>PhysicsJoint</c> / 附属刚体 / 子实体视觉变换。
		/// </summary>
		public virtual void OnPhysicsStep(float deltaTime)
		{
		}

		public virtual void Dispose()
		{
		}

		public virtual string Describe()
		{
			return Kind + " " + Info.PartType + "#" + Info.PartIndex + " enabled=" + Enabled;
		}

		protected float3 Position()
		{
			return PartGameplayUtil.Position(Part);
		}

		protected quaternion Rotation()
		{
			return PartGameplayUtil.Rotation(Part);
		}

		protected float3 Forward()
		{
			return math.mul(Rotation(), new float3(1f, 0f, 0f));
		}

		protected float3 Down()
		{
			return math.mul(Rotation(), new float3(0f, -1f, 0f));
		}

		protected float3 Up()
		{
			return math.mul(Rotation(), new float3(0f, 1f, 0f));
		}
	}

	public enum PartGameplayKind
	{
		None = 0,
		GrappleHook = 1,
		AutoGun = 2,
		Generator = 3,
		AutoControlLight = 4,
		DecelerationLight = 5,
		Rocket = 6,
		TNT = 7,
		Balloon = 8,
		Umbrella = 9,
		PoweredUmbrella = 10,
		Spring = 11,
		Kicker = 12,
		TimeBomb = 13,
		Bellows = 14,
		MotorWheel = 15,
		JetEngine = 16,
		Wing = 17,
		StickyWheel = 18,
		OffRoadWheel = 19,
		Gearbox = 20,
		CircuitSwitch = 21,
		Sandbag = 22,
		Rope = 23,
		Egg = 24,
		PointLight = 25,
		SpotLight = 26,
		Pumpkin = 27,
		FuelBox = 28,
		FuelTube = 29,
		Pig = 30,
		ManualGun = 31,
		ModCustom = 100
	}
}
