#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Bpsim.Parts;
using Bpsim.Parts.Gameplay;
using Bpsim.Parts.Simulation;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Physics.Extensions;
using Unity.Transforms;
using UnityEngine;

namespace Bpsim.QA
{
	public sealed partial class PartGameplayQA
	{
		private const string TrackSavePath = "savefile/履带测试";

		/// <summary>
		/// Runs the saved track loop under gravity and measures slip for each driven wheel
		/// throughout the last second using contact velocities and actual tread travel.
		/// </summary>
		private IEnumerator TrackSaveLoopRoutine()
		{
			Line("-- track loop begin");
			PartManager manager = PartManager.Instance;
			if (manager == null || !manager.IsReady)
			{
				Line("-- track loop FAIL: PartManager unavailable");
				yield break;
			}
			string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", TrackSavePath));
			if (!File.Exists(path))
			{
				Line("-- track loop FAIL: missing " + path);
				yield break;
			}

			var settings = UserSettings.Instance.SimulationSettings;
			SimulationType previousBackend = settings.SimulationType;
			float previousGravity = settings.GravityY;
			bool previousJoints = settings.CreateJoints;
			bool previousMega = settings.MegaStructure;
			PartScene previousScene = manager.ActiveScene;
			PartScene testScene = null;
			try
			{
				settings.CreateJoints = true;
				settings.MegaStructure = false;
				// 真实重力：链条会自己垂下来压在地上/轮子上，这才是玩家看到的状态。
				settings.GravityY = -9.81f;
				foreach (SimulationType backend in new[] { SimulationType.UnityPhysics, SimulationType.HavokPhysics, SimulationType.AnvilPhysics })
				{
					Line("-- track loop " + backend + " load");
					if (manager.IsSimulating) manager.EndSimulation();
					settings.SimulationType = backend;
					PartScene loaded = null;
					Action<PartScene> onLoaded = scene => loaded = scene;
					manager.SceneLoaded += onLoaded;
					try
					{
						using (Stream stream = File.OpenRead(path))
							manager.LoadScene(stream, "GameplayQA_TrackLoop_" + backend, SchematicsFormat.Auto, flatGround: true);
					}
					finally
					{
						manager.SceneLoaded -= onLoaded;
					}
					if (loaded == null)
					{
						Line("-- track loop " + backend + " FAIL: load event missing");
						continue;
					}
					testScene = loaded;
					manager.SelectScene(loaded.SceneID);
					manager.StartSimulation();
					yield return new WaitForSeconds(0.5f);

					EntityManager em = PartGameplayUtil.Em;
					using EntityQuery physicsSteps = em.CreateEntityQuery(ComponentType.ReadOnly<PhysicsStep>());
					bool expectedBackend = physicsSteps.TryGetSingleton(out PhysicsStep physicsStep) && physicsStep.SimulationType == backend;
					bool expectedThreading = (physicsStep.MultiThreaded != 0) == (backend != SimulationType.HavokPhysics);
					var runtimeParts = manager.PartSimulator.Unmanaged.Parts;
					var wheels = new List<Entity>();
					var links = new List<Entity>();
					for (int i = 0; i < runtimeParts.Length; i++)
					{
						Entity part = runtimeParts[i];
						PartTypeValue type = em.GetComponentData<PartTypeValue>(part);
						if (type.Type == PartType.MotorWheel && type.Index == 7) wheels.Add(part);
						if (!em.HasComponent<HingePlate>(part)) continue;
						HingePlate plate = em.GetComponentData<HingePlate>(part);
						foreach (Entity half in new[] { plate.Left, plate.Right })
							if (em.Exists(half) && em.HasComponent<PhysicsVelocity>(half)) links.Add(half);
					}
					if (wheels.Count != 2 || links.Count < 8)
					{
						Line("-- track loop " + backend + " FAIL: wheels=" + wheels.Count + " links=" + links.Count);
						manager.EndSimulation();
						yield return null;
						manager.UnloadScene(loaded.SceneID);
						testScene = null;
						if (previousScene != null) manager.SelectScene(previousScene.SceneID);
						continue;
					}

					float3 loopCenter = float3.zero;
					for (int i = 0; i < links.Count; i++)
						loopCenter += em.GetComponentData<LocalToWorld>(links[i]).Position;
					loopCenter /= links.Count;
					float3 startCenter = loopCenter;
					float startRadius = 0f;
					for (int i = 0; i < links.Count; i++)
						startRadius = math.max(startRadius, math.length(
							em.GetComponentData<LocalToWorld>(links[i]).Position - startCenter));
					Line("-- track loop " + backend + " start center=" + startCenter + " radius=" + startRadius.ToString("F2")
						+ " wheelRadius=" + em.GetComponentData<Wheel>(wheels[0]).Radius.ToString("F2"));

					foreach (Entity wheel in wheels)
					{
						Wheel value = em.GetComponentData<Wheel>(wheel);
						value.Enabled = true;
						value.ThrottleTimer = 0f;
						value.Throttle = 0f;
						em.SetComponentData(wheel, value);
					}
					yield return new WaitForSeconds(2f);
					int sampleCount = 0;
					float previousStep = Time.fixedTime;
					float endSampling = Time.time + 1f;
					int[] contactSamples = new int[wheels.Count];
					int[] points = new int[wheels.Count];
					float[] slip = new float[wheels.Count];
					float[] peakSlip = new float[wheels.Count];
					float[] tread = new float[wheels.Count];
					var rolling = new TrackRollingSample[wheels.Count];
					while (Time.time < endSampling)
					{
						yield return null;
						float currentStep = Time.fixedTime;
						if (currentStep == previousStep) continue;
						previousStep = currentStep;
						sampleCount++;
						for (int w = 0; w < wheels.Count; w++)
						{
							int contacts = MeasureTrackSlip(em, wheels[w], links, ref slip[w], ref peakSlip[w],
								ref tread[w], ref rolling[w]);
							if (contacts > 0) contactSamples[w]++;
							points[w] += contacts;
						}
					}

					// 履带是一个闭环：转起来时上半环和下半环的线速度**反向**，所以不能按
					// 「所有链节同向」判定 —— 那恰好是错的。真正要测的是环的角速度：
					// 每个链节按 cross(r, v) 累加角动量，除以转动惯量。
					float3 endCenter = float3.zero;
					int live = 0;
					for (int i = 0; i < links.Count; i++)
					{
						if (!em.Exists(links[i]) || !em.HasComponent<LocalToWorld>(links[i])) continue;
						endCenter += em.GetComponentData<LocalToWorld>(links[i]).Position;
						live++;
					}
					if (live > 0) endCenter /= live;

					float angularMomentum = 0f;
					float inertia = 0f;
					float maxRadius = 0f;
					int alive = 0;
					for (int i = 0; i < links.Count; i++)
					{
						if (!em.Exists(links[i]) || !em.HasComponent<LocalToWorld>(links[i])
							|| !em.HasComponent<PhysicsVelocity>(links[i])) continue;
						float3 radial = em.GetComponentData<LocalToWorld>(links[i]).Position - endCenter;
						float3 velocity = em.GetComponentData<PhysicsVelocity>(links[i]).Linear;
						angularMomentum += math.cross(radial, velocity).z;
						inertia += math.lengthsq(radial);
						maxRadius = math.max(maxRadius, math.length(radial));
						alive++;
					}
					float omega = inertia > 1e-4f ? angularMomentum / inertia : 0f;
					// 链节中心处的等效线速度 = ω * 环半径，用玩家能感知的量做门槛。
					float rimSpeed = math.abs(omega) * maxRadius;
					// 环必须还是「一圈」：半径明显长过起始半径就说明链节被拽散了。
					bool intact = maxRadius <= startRadius * 1.6f;

					bool grip = true;
					string contactReport = "";
					for (int w = 0; w < wheels.Count; w++)
					{
						float meanSlip = slip[w] / math.max(1, points[w]);
						float meanTread = tread[w] / math.max(1, points[w]);
						grip &= sampleCount >= 12 && contactSamples[w] >= sampleCount / 2 && meanTread >= 0.20f
							&& peakSlip[w] <= 0.01f && rolling[w].Count >= contactSamples[w] / 2
							&& rolling[w].PeakError <= 0.002f;
						contactReport += $" wheel{w + 1}=({contactSamples[w]}/{sampleCount} contact samples," +
							$" tread={meanTread:F2} m/s, meanSlip={meanSlip:F4} m/s, peakSlip={peakSlip[w]:F4} m/s," +
							$" rolling={rolling[w].Count} steps, peakTravelError={1000f * rolling[w].PeakError:F2} mm)";
					}
					bool rotates = expectedBackend && expectedThreading && alive == links.Count && rimSpeed >= 0.20f && intact && grip
						&& math.abs(endCenter.x - startCenter.x) >= 0.50f;
					string trace = "";
					for (int i = 0; i < math.min(4, links.Count); i++)
						trace += " (" + em.GetComponentData<LocalToWorld>(links[i]).Position.x.ToString("F1")
							+ "," + em.GetComponentData<LocalToWorld>(links[i]).Position.y.ToString("F1") + ")";
					Line("-- track loop " + backend + " " + (rotates ? "PASS" : "FAIL")
						+ " links=" + links.Count + " alive=" + alive
						+ " omega=" + omega.ToString("F3") + " rad/s"
						+ " beltSpeed=" + rimSpeed.ToString("F2") + " m/s" + contactReport
						+ " grip=" + grip
						+ " startRadius=" + startRadius.ToString("F2")
						+ " radius=" + maxRadius.ToString("F2")
						+ " intact=" + intact
						+ " actualBackend=" + physicsStep.SimulationType
						+ " multiThreaded=" + physicsStep.MultiThreaded
						+ " pos=" + trace
						+ " drift=" + math.distance(endCenter, startCenter).ToString("F2")
						+ " ground=" + (testScene != null && testScene.State.UseFlatGround));

					manager.EndSimulation();
					yield return null;
					manager.UnloadScene(loaded.SceneID);
					testScene = null;
					if (previousScene != null) manager.SelectScene(previousScene.SceneID);
				}
			}
			finally
			{
				if (manager.IsSimulating) manager.EndSimulation();
				if (testScene != null) manager.UnloadScene(testScene.SceneID);
				if (previousScene != null) manager.SelectScene(previousScene.SceneID);
				settings.SimulationType = previousBackend;
				settings.GravityY = previousGravity;
				settings.CreateJoints = previousJoints;
				settings.MegaStructure = previousMega;
			}
		}

		private struct TrackRollingSample
		{
			public Entity Link;
			public float3 LocalPoint;
			public float2 Radial;
			public int ContactTick;
			public float TreadAngle;
			public int Count;
			public float PeakError;
		}

		private static int MeasureTrackSlip(EntityManager em, Entity wheelEntity, List<Entity> links,
			ref float totalSlip, ref float peakSlip, ref float totalTread, ref TrackRollingSample rolling)
		{
			if (!em.Exists(wheelEntity) || !em.HasComponent<PhysicsVelocity>(wheelEntity)) return 0;
			Wheel wheel = em.GetComponentData<Wheel>(wheelEntity);
			LocalTransform pose = em.GetComponentData<LocalTransform>(wheelEntity);
			PhysicsMass mass = em.GetComponentData<PhysicsMass>(wheelEntity);
			PhysicsVelocity velocity = em.GetComponentData<PhysicsVelocity>(wheelEntity);
			float3 center = pose.Position + math.rotate(pose.Rotation, wheel.TreadCenter);
			float3 centerVelocity = velocity.GetLinearVelocity(mass, pose.Position, pose.Rotation, center);
			Entity nextLink = Entity.Null;
			float3 nextLocalPoint = default;
			float2 nextRadial = default;
			int count = 0;
			foreach (Entity link in links)
			{
				if (!em.Exists(link) || !em.HasComponent<PhysicsVelocity>(link)) continue;
				LocalTransform linkPose = em.GetComponentData<LocalTransform>(link);
				var body = new RigidBody
				{
					Collider = em.GetComponentData<PhysicsCollider>(link).Value,
					WorldFromBody = new RigidTransform(linkPose.Rotation, linkPose.Position),
					Scale = 1f
				};
				var input = new PointDistanceInput
				{
					Position = center,
					MaxDistance = wheel.Radius + 0.04f,
					Filter = CollisionFilter.Default
				};
				if (!body.CalculateDistance(input, out DistanceHit contact)) continue;
				float3 tangent = math.normalizesafe(math.cross(new float3(0f, 0f, 1f), contact.Position - center));
				if (math.lengthsq(tangent) < 0.5f) continue;
				float3 tireVelocity = velocity.GetLinearVelocity(mass, pose.Position, pose.Rotation, contact.Position);
				tireVelocity += tangent * wheel.TrackTreadSpeed;
				float3 linkVelocity = em.GetComponentData<PhysicsVelocity>(link).GetLinearVelocity(
					em.GetComponentData<PhysicsMass>(link), linkPose.Position, linkPose.Rotation, contact.Position);
				float slip = math.abs(math.dot(tireVelocity - linkVelocity, tangent));
				totalSlip += slip;
				peakSlip = math.max(peakSlip, slip);
				totalTread += math.abs(math.dot(tireVelocity - centerVelocity, tangent));
				count++;

				if (link == rolling.Link && wheel.ContactTicks == rolling.ContactTick + 1)
				{
					float2 radial = (math.rotate(linkPose.Rotation, rolling.LocalPoint) + linkPose.Position - center).xy;
					float plateAngle = math.atan2(rolling.Radial.x * radial.y - rolling.Radial.y * radial.x,
						math.dot(rolling.Radial, radial));
					float tireAngle = math.radians(Mathf.DeltaAngle(rolling.TreadAngle, wheel.Angle));
					float travelError = math.abs(tireAngle - plateAngle) * wheel.Radius;
					rolling.PeakError = math.max(rolling.PeakError, travelError);
					rolling.Count++;
				}
				// Follow the plate selected by the wheel. The world-space distance
				// query above independently verifies that this plate is still touching.
				if (link != wheel.TrackRollingLink) continue;
				nextLink = link;
				nextLocalPoint = math.rotate(math.inverse(linkPose.Rotation), contact.Position - linkPose.Position);
				nextRadial = (contact.Position - center).xy;
			}
			rolling.Link = nextLink;
			rolling.LocalPoint = nextLocalPoint;
			rolling.Radial = nextRadial;
			rolling.ContactTick = wheel.ContactTicks;
			rolling.TreadAngle = wheel.Angle;
			return count;
		}

		private IEnumerator TrackSaveWheelDriveRoutine()
		{
			Line("-- track save begin");
			PartManager manager = PartManager.Instance;
			if (manager == null || !manager.IsReady)
			{
				Line("-- track save FAIL: PartManager unavailable");
				yield break;
			}

			string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", TrackSavePath));
			if (!File.Exists(path))
			{
				Line("-- track save FAIL: missing " + path);
				yield break;
			}

			var settings = UserSettings.Instance.SimulationSettings;
			SimulationType previousBackend = settings.SimulationType;
			float previousGravity = settings.GravityY;
			bool previousJoints = settings.CreateJoints;
			bool previousMega = settings.MegaStructure;
			PartScene previousScene = manager.ActiveScene;
			PartScene testScene = null;
			try
			{
				settings.CreateJoints = true;
				settings.MegaStructure = false;
				settings.GravityY = 0f;
				foreach (SimulationType backend in new[] { SimulationType.UnityPhysics, SimulationType.HavokPhysics, SimulationType.AnvilPhysics })
				{
					Line("-- track save " + backend + " load");
					if (manager.IsSimulating) manager.EndSimulation();
					settings.SimulationType = backend;
					PartScene loaded = null;
					Action<PartScene> onLoaded = scene => loaded = scene;
					manager.SceneLoaded += onLoaded;
					try
					{
						using (Stream stream = File.OpenRead(path))
							manager.LoadScene(stream, "GameplayQA_TrackSave_" + backend, SchematicsFormat.Auto);
					}
					finally
					{
						manager.SceneLoaded -= onLoaded;
					}
					if (loaded == null)
					{
						Line("-- track save " + backend + " FAIL: load event missing");
						continue;
					}
					testScene = loaded;
					manager.SelectScene(loaded.SceneID);
					Line("-- track save " + backend + " start");
					manager.StartSimulation();
					Line("-- track save " + backend + " started=" + manager.IsSimulating);
					yield return new WaitForSeconds(0.2f);

					EntityManager em = PartGameplayUtil.Em;
					var runtimeParts = manager.PartSimulator.Unmanaged.Parts;
					Entity leftWheel = Entity.Null;
					Entity rightWheel = Entity.Null;
					Entity nearestLeftTrack = Entity.Null;
					Entity nearestRightTrack = Entity.Null;
					float leftDistance = float.MaxValue;
					float rightDistance = float.MaxValue;
					int wheelCount = 0;
					for (int i = 0; i < runtimeParts.Length; i++)
					{
						Entity part = runtimeParts[i];
						PartTypeValue type = em.GetComponentData<PartTypeValue>(part);
						if (type.Type == PartType.MotorWheel && type.Index == 7)
						{
							wheelCount++;
							if (leftWheel == Entity.Null) leftWheel = part;
							else if (rightWheel == Entity.Null) rightWheel = part;
						}
					}
					if (wheelCount != 2)
					{
						Line("-- track save " + backend + " FAIL: expected 2 MotorWheel#7, found " + wheelCount);
						manager.EndSimulation();
						yield return null;
						manager.UnloadScene(loaded.SceneID);
						testScene = null;
						if (previousScene != null) manager.SelectScene(previousScene.SceneID);
						continue;
					}

					float3 leftPosition = PartGameplayUtil.Position(leftWheel);
					float3 rightPosition = PartGameplayUtil.Position(rightWheel);
					for (int i = 0; i < runtimeParts.Length; i++)
					{
						Entity part = runtimeParts[i];
						if (!em.HasComponent<HingePlate>(part)) continue;
						HingePlate plate = em.GetComponentData<HingePlate>(part);
						foreach (Entity half in new[] { plate.Left, plate.Right })
						{
							if (!em.Exists(half) || !em.HasComponent<LocalTransform>(half)) continue;
							float3 position = em.GetComponentData<LocalTransform>(half).Position;
							float leftCandidate = Unity.Mathematics.math.distancesq(position, leftPosition);
							if (leftCandidate < leftDistance) { leftDistance = leftCandidate; nearestLeftTrack = half; }
							float rightCandidate = Unity.Mathematics.math.distancesq(position, rightPosition);
							if (rightCandidate < rightDistance) { rightDistance = rightCandidate; nearestRightTrack = half; }
						}
					}
					string wheelDiag = "wheelPos=" + leftPosition + "/" + rightPosition;
					wheelDiag += " wheelLocal=" + DescribeTransform(em, leftWheel) + "/" + DescribeTransform(em, rightWheel);
					if (em.HasComponent<PhysicsCollider>(leftWheel))
					{
						CollisionFilter filter = em.GetComponentData<PhysicsCollider>(leftWheel).Value.Value.GetCollisionFilter();
						wheelDiag += " wheelFilter=" + filter.BelongsTo + "/" + filter.CollidesWith;
					}
					wheelDiag += " track=" + nearestLeftTrack + "/" + nearestRightTrack;
					if (nearestLeftTrack != Entity.Null && em.HasComponent<PhysicsCollider>(nearestLeftTrack))
					{
						CollisionFilter filter = em.GetComponentData<PhysicsCollider>(nearestLeftTrack).Value.Value.GetCollisionFilter();
						wheelDiag += " trackFilter=" + filter.BelongsTo + "/" + filter.CollidesWith;
					}
					wheelDiag += " trackDistance=" + math.sqrt(leftDistance).ToString("F3") + "/" + math.sqrt(rightDistance).ToString("F3");
					if (nearestLeftTrack != Entity.Null && em.HasComponent<PhysicsCollider>(leftWheel))
					{
						CollisionFilter wheelFilter = em.GetComponentData<PhysicsCollider>(leftWheel).Value.Value.GetCollisionFilter();
						CollisionFilter trackFilter = em.GetComponentData<PhysicsCollider>(nearestLeftTrack).Value.Value.GetCollisionFilter();
						wheelDiag += " collisionEnabled=" + CollisionFilter.IsCollisionEnabled(wheelFilter, trackFilter);
					}
					Line("-- track save " + backend + " " + wheelDiag);

					Wheel leftBefore = em.GetComponentData<Wheel>(leftWheel);
					Wheel rightBefore = em.GetComponentData<Wheel>(rightWheel);
					leftBefore.Enabled = true;
					leftBefore.ThrottleTimer = 0f;
					leftBefore.Throttle = 0f;
					rightBefore.Enabled = true;
					rightBefore.ThrottleTimer = 0f;
					rightBefore.Throttle = 0f;
					em.SetComponentData(leftWheel, leftBefore);
					em.SetComponentData(rightWheel, rightBefore);
					yield return new WaitForSeconds(2f);

					Wheel leftAfter = em.GetComponentData<Wheel>(leftWheel);
					Wheel rightAfter = em.GetComponentData<Wheel>(rightWheel);
					float3 leftDirection = math.normalizesafe(leftAfter.LastForceDirection, new float3(1f, 0f, 0f));
					float3 rightDirection = math.normalizesafe(rightAfter.LastForceDirection, new float3(1f, 0f, 0f));
					float leftWheelSpeed = em.HasComponent<PhysicsVelocity>(leftWheel) ? math.dot(em.GetComponentData<PhysicsVelocity>(leftWheel).Linear, leftDirection) : 0f;
					float rightWheelSpeed = em.HasComponent<PhysicsVelocity>(rightWheel) ? math.dot(em.GetComponentData<PhysicsVelocity>(rightWheel).Linear, rightDirection) : 0f;
					float leftTrackSpeed = nearestLeftTrack != Entity.Null && em.HasComponent<PhysicsVelocity>(nearestLeftTrack) ? math.dot(em.GetComponentData<PhysicsVelocity>(nearestLeftTrack).Linear, leftDirection) : 0f;
					float rightTrackSpeed = nearestRightTrack != Entity.Null && em.HasComponent<PhysicsVelocity>(nearestRightTrack) ? math.dot(em.GetComponentData<PhysicsVelocity>(nearestRightTrack).Linear, rightDirection) : 0f;
					float leftTrackReaction = TrackReactionSpeed(em, runtimeParts, leftPosition, leftDirection, leftAfter.Throttle, leftAfter.Radius);
					float rightTrackReaction = TrackReactionSpeed(em, runtimeParts, rightPosition, rightDirection, rightAfter.Throttle, rightAfter.Radius);
					bool powered = leftAfter.Enabled && rightAfter.Enabled && leftAfter.MaximumForce > 0f && rightAfter.MaximumForce > 0f;
					bool contacts = leftAfter.ContactTicks - leftBefore.ContactTicks > 10 && rightAfter.ContactTicks - rightBefore.ContactTicks > 10;
					bool leftReaction = math.abs(leftTrackSpeed) >= 0.2f && leftTrackSpeed * leftAfter.Throttle < 0f;
					bool rightReaction = math.abs(rightTrackSpeed) >= 0.2f && rightTrackSpeed * rightAfter.Throttle < 0f;
					bool reaction = leftReaction || rightReaction || leftTrackReaction >= 0.2f || rightTrackReaction >= 0.2f;
					bool pass = powered && contacts && reaction;
					Line("-- track save " + backend + " " + (pass ? "PASS" : "FAIL")
						+ " enabled=" + leftAfter.Enabled + "/" + rightAfter.Enabled
						+ " maxForce=" + leftAfter.MaximumForce.ToString("F1") + "/" + rightAfter.MaximumForce.ToString("F1")
						+ " contacts=" + (leftAfter.ContactTicks - leftBefore.ContactTicks) + "/" + (rightAfter.ContactTicks - rightBefore.ContactTicks)
						+ " tangent=" + leftDirection + "/" + rightDirection
						+ " wheelTangentV=" + leftWheelSpeed.ToString("F2") + "/" + rightWheelSpeed.ToString("F2")
						+ " throttle=" + leftAfter.Throttle.ToString("F2") + "/" + rightAfter.Throttle.ToString("F2")
						+ " nearestTrackTangentV=" + leftTrackSpeed.ToString("F2") + "/" + rightTrackSpeed.ToString("F2")
						+ " nearbyReverseTrackV=" + leftTrackReaction.ToString("F2") + "/" + rightTrackReaction.ToString("F2"));

					manager.EndSimulation();
					yield return null;
					manager.UnloadScene(loaded.SceneID);
					testScene = null;
					if (previousScene != null) manager.SelectScene(previousScene.SceneID);
				}
			}
			finally
			{
				if (manager.IsSimulating) manager.EndSimulation();
				if (testScene != null) manager.UnloadScene(testScene.SceneID);
				if (previousScene != null) manager.SelectScene(previousScene.SceneID);
				settings.SimulationType = previousBackend;
				settings.GravityY = previousGravity;
				settings.CreateJoints = previousJoints;
				settings.MegaStructure = previousMega;
			}
		}

		private static float TrackReactionSpeed(EntityManager em, NativeArray<Entity> runtimeParts, float3 wheelPosition,
			float3 tangent, float throttle, float radius)
		{
			float best = 0f;
			for (int i = 0; i < runtimeParts.Length; i++)
			{
				Entity part = runtimeParts[i];
				if (!em.HasComponent<HingePlate>(part)) continue;
				HingePlate plate = em.GetComponentData<HingePlate>(part);
				foreach (Entity half in new[] { plate.Left, plate.Right })
				{
					if (!em.Exists(half) || !em.HasComponent<LocalToWorld>(half) || !em.HasComponent<PhysicsVelocity>(half)) continue;
					float distance = math.distance(em.GetComponentData<LocalToWorld>(half).Position, wheelPosition);
					if (distance > radius + 1.0f) continue;
					float speed = math.dot(em.GetComponentData<PhysicsVelocity>(half).Linear, tangent);
					if (speed * throttle < 0f) best = math.max(best, math.abs(speed));
				}
			}
			return best;
		}

			private static string DescribeTransform(EntityManager em, Entity entity)
			{
				string value = entity.ToString();
				if (em.HasComponent<PartTransform>(entity))
				{
					PartTransform grid = em.GetComponentData<PartTransform>(entity);
					value += " grid=" + grid.X + "," + grid.Y + ",r" + grid.Rotation;
				}
				if (em.HasComponent<LocalTransform>(entity)) value += " lt=" + em.GetComponentData<LocalTransform>(entity).Position;
				if (em.HasComponent<LocalToWorld>(entity)) value += " ltw=" + em.GetComponentData<LocalToWorld>(entity).Position;
				if (em.HasComponent<Parent>(entity)) value += " parent=" + em.GetComponentData<Parent>(entity).Value;
				return value;
			}
	}
}
#endif
