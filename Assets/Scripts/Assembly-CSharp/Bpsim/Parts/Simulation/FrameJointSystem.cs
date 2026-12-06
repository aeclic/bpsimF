using Bpsim.Collections;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.Scripting;

namespace Bpsim.Parts.Simulation
{
	[UpdateInGroup(typeof(PartSimulationSystemGroup))]
	internal partial class FrameJointSystem : SystemBase
	{
		[BurstCompile]
		private struct BuildFrameJointsJob : IJob
		{
			public EntityCommandBuffer CommandBuffer;

			[ReadOnly]
			public ComponentLookup<WorldTransform> WorldTransformLookup;

			[ReadOnly]
			public ComponentLookup<PartTypeValue> PartTypeLookup;

			[ReadOnly]
			public ComponentLookup<PartTransform> PartTransformLookup;

			[ReadOnly]
			public PartAspect.Lookup PartAspectLookup;

			[ReadOnly]
			public BufferLookup<PartRemoteConnection> RemoteLookup;

			[ReadOnly]
			public NativeArray<Entity> Parts;

			public float ConnectionStrength;

			private struct FrameNode
			{
				public Entity Entity;
				public byte Mask;
				public int X;
				public int Y;
				public int ConnectedComponent;
				public int BracketComponent;
			}

			private static long PackCellKey(int cx, int cy)
			{
				return ((long)cx << 32) | (uint)cy;
			}

			public void Execute()
			{
				NativeList<FrameNode> frames = new NativeList<FrameNode>(256, Allocator.Temp);
				NativeList<int> bracketFrameIndices = new NativeList<int>(256, Allocator.Temp);
				foreach (Entity part in Parts)
				{
					if (RemoteLookup.HasBuffer(part)) continue;
					Entity value = part;
					PartAspect partAspect = PartAspectLookup[value];
					// 变体按基部件归类（BaseTypeInfo 是建实体时预烘的，不会查托管字典）。
					PartTypeInfo typeInfo = partAspect.BaseTypeInfo;
					bool flag = false;
					if (partAspect.ContainedPart != Entity.Null)
					{
						flag = PartTypeLookup[partAspect.ContainedPart].Value.BelongsTo(new PartTypeInfo(PartType.SpringBoxingGlove, 4));
					}
					byte b = 0;
					if (typeInfo.PartType == PartType.MetalFrame && flag)
					{
						b |= 1;
					}
					if (typeInfo.PartType == PartType.WoodenFrame && flag)
					{
						b |= 2;
					}
					if (typeInfo.BelongsTo(BasePart.LightFrame))
					{
						b |= 4;
					}
					if (typeInfo.BelongsTo(BasePart.BracketFrame))
					{
						b |= 8;
						bracketFrameIndices.Add(frames.Length);
					}
					if (b > 0)
					{
						frames.Add(new FrameNode
						{
							Entity = value,
							Mask = b,
							X = partAspect.CoordX,
							Y = partAspect.CoordY,
							ConnectedComponent = partAspect.ConnectedComponent,
							BracketComponent = 0
						});
					}
				}
				int length = frames.Length;
				if (length < 2)
				{
					frames.Dispose();
					bracketFrameIndices.Dispose();
					return;
				}
				// O(N) 4-connected bracket grouping via integer grid hash instead of O(N^2) all-pairs scan.
				int bracketCount = bracketFrameIndices.Length;
				if (bracketCount > 0)
				{
					NativeDisjointSet disjointSet = new NativeDisjointSet(bracketCount, Allocator.Temp);
					NativeParallelMultiHashMap<long, int> bracketGrid = new NativeParallelMultiHashMap<long, int>(math.max(bracketCount * 2, 16), Allocator.Temp);
					for (int bIdx = 0; bIdx < bracketCount; bIdx++)
					{
						FrameNode node = frames[bracketFrameIndices[bIdx]];
						bracketGrid.Add(PackCellKey(node.X, node.Y), bIdx);
					}
					for (int bIdx = 0; bIdx < bracketCount; bIdx++)
					{
						FrameNode node = frames[bracketFrameIndices[bIdx]];
						// Check +X and +Y neighbors (symmetric union covers -X and -Y).
						for (int dir = 0; dir < 2; dir++)
						{
							int nx = node.X + (dir == 0 ? 1 : 0);
							int ny = node.Y + (dir == 1 ? 1 : 0);
							long key = PackCellKey(nx, ny);
							if (bracketGrid.TryGetFirstValue(key, out int otherBracket, out var it))
							{
								do
								{
									disjointSet.Union(bIdx, otherBracket);
								}
								while (bracketGrid.TryGetNextValue(out otherBracket, ref it));
							}
						}
					}
					int componentCount;
					NativeArray<int> componentIndexes = disjointSet.GetComponentIndexes(Allocator.Temp, out componentCount);
					for (int l = 0; l < bracketCount; l++)
					{
						int frameIdx = bracketFrameIndices[l];
						FrameNode node = frames[frameIdx];
						node.BracketComponent = componentIndexes[l];
						frames[frameIdx] = node;
					}
					componentIndexes.Dispose();
					bracketGrid.Dispose();
					disjointSet.Dispose();
				}
				NativeArray<NativeHeap<ComparableTuple<float, int>>> nativeArray2 = new NativeArray<NativeHeap<ComparableTuple<float, int>>>(length, Allocator.Temp);
				for (int m = 0; m < length; m++)
				{
					nativeArray2[m] = new NativeHeap<ComparableTuple<float, int>>(64, Allocator.Temp);
				}
				// Spatial hash grid (cell size = 32, matching the max search radius 32):
				// any pair with distance <= 32 is guaranteed to lie in the same cell or one of its 8 neighbors,
				// turning the O(N^2) all-pairs scan into O(N * localDensity) with identical pair coverage.
				const int CellSize = 32;
				NativeParallelMultiHashMap<long, int> spatialGrid = new NativeParallelMultiHashMap<long, int>(math.max(length * 2, 16), Allocator.Temp);
				for (int n = 0; n < length; n++)
				{
					FrameNode node = frames[n];
					int cx = (int)math.floor(node.X / (float)CellSize);
					int cy = (int)math.floor(node.Y / (float)CellSize);
					spatialGrid.Add(PackCellKey(cx, cy), n);
				}
				for (int n = 0; n < length; n++)
				{
					FrameNode nodeA = frames[n];
					int cx = (int)math.floor(nodeA.X / (float)CellSize);
					int cy = (int)math.floor(nodeA.Y / (float)CellSize);
					NativeHeap<ComparableTuple<float, int>> heapA = nativeArray2[n];
					for (int ox = -1; ox <= 1; ox++)
					{
						for (int oy = -1; oy <= 1; oy++)
						{
							long cellKey = PackCellKey(cx + ox, cy + oy);
							if (!spatialGrid.TryGetFirstValue(cellKey, out int num3, out var it))
							{
								continue;
							}
							do
							{
								if (num3 <= n)
								{
									continue;
								}
								FrameNode nodeB = frames[num3];
								byte b2 = (byte)(nodeA.Mask & nodeB.Mask);
								if (b2 == 0 || !(((b2 & 8) > 0) ? (nodeA.BracketComponent == nodeB.BracketComponent) : (nodeA.ConnectedComponent == nodeB.ConnectedComponent)))
								{
									continue;
								}
								float dx = nodeB.X - nodeA.X;
								float dy = nodeB.Y - nodeA.Y;
								float num4 = dx * dx + dy * dy;
								int num5 = (((b2 & 3) > 0) ? 64 : 32);
								float num6 = (((b2 & 3) > 0) ? 32f : 16f);
								if (num4 >= 2f && num4 <= num6 * num6)
								{
									if (heapA.Count < num5)
									{
										heapA.Push(new ComparableTuple<float, int>(0f - num4, num3));
									}
									else if (num4 < 0f - heapA.Peek().Item1)
									{
										heapA.PopAndPush(new ComparableTuple<float, int>(0f - num4, num3));
									}
									NativeHeap<ComparableTuple<float, int>> heapB = nativeArray2[num3];
									if (heapB.Count < num5)
									{
										heapB.Push(new ComparableTuple<float, int>(0f - num4, n));
									}
									else if (num4 < 0f - heapB.Peek().Item1)
									{
										heapB.PopAndPush(new ComparableTuple<float, int>(0f - num4, n));
									}
									nativeArray2[num3] = heapB;
								}
							}
							while (spatialGrid.TryGetNextValue(out num3, ref it));
						}
					}
					nativeArray2[n] = heapA;
				}
				spatialGrid.Dispose();
				NativeParallelHashSet<ComparableTuple<Entity, Entity>> nativeParallelHashSet = new NativeParallelHashSet<ComparableTuple<Entity, Entity>>(256, Allocator.Temp);
				for (int num7 = 0; num7 < length; num7++)
				{
					Entity item3 = frames[num7].Entity;
					foreach (ComparableTuple<float, int> unorderedItem in nativeArray2[num7].UnorderedItems)
					{
						Entity item4 = frames[unorderedItem.Item2].Entity;
						nativeParallelHashSet.Add((item3.Index < item4.Index) ? new ComparableTuple<Entity, Entity>(item3, item4) : new ComparableTuple<Entity, Entity>(item4, item3));
					}
				}
				foreach (ComparableTuple<Entity, Entity> item5 in nativeParallelHashSet)
				{
					float connectionStrength = ConnectionStrength;
					PartSimulatorUnmanaged.AddFixedJoint(CommandBuffer, WorldTransformLookup, item5.Item1, item5.Item2, connectionStrength, enableCollision: false);
				}
				nativeParallelHashSet.Dispose();
				foreach (NativeHeap<ComparableTuple<float, int>> item6 in nativeArray2)
				{
					item6.Dispose();
				}
				frames.Dispose();
				bracketFrameIndices.Dispose();
				nativeArray2.Dispose();
			}
		}

		private PartSimulator m_pendingSimulator;

		private EntityCommandBufferSystem m_commandBufferSystem;

		private ComponentLookup<WorldTransform> __Unity_Transforms_WorldTransform_RO_ComponentLookup;

		private ComponentLookup<PartTypeValue> __Bpsim_Parts_PartTypeValue_RO_ComponentLookup;

		private ComponentLookup<PartTransform> __Bpsim_Parts_PartTransform_RO_ComponentLookup;

		public void RequestBuild(PartSimulator simulator)
		{
			m_pendingSimulator = simulator;
		}

		[Preserve]
		protected override void OnCreate()
		{
			m_commandBufferSystem = base.World.GetOrCreateSystemManaged<EndFixedStepSimulationEntityCommandBufferSystem>();
		}

		[Preserve]
		protected override void OnUpdate()
		{
			PartSimulator simulator = m_pendingSimulator;
			if (simulator != null)
			{
				m_pendingSimulator = null;
				PartManager manager = PartManager.Instance;
				if (manager == null || !manager.IsSimulating || manager.PartSimulator != simulator) return;
				SimulationSettings simulationSettings = UserSettings.Instance.SimulationSettings;
				float num = (simulationSettings.InfiniteConnectionStrength ? float.PositiveInfinity : simulationSettings.ConnectionStrengthFactor);
				__Bpsim_Parts_PartTransform_RO_ComponentLookup.Update(ref base.CheckedStateRef);
				__Bpsim_Parts_PartTypeValue_RO_ComponentLookup.Update(ref base.CheckedStateRef);
				__Unity_Transforms_WorldTransform_RO_ComponentLookup.Update(ref base.CheckedStateRef);
				base.Dependency = IJobExtensions.Schedule(new BuildFrameJointsJob
				{
					CommandBuffer = m_commandBufferSystem.CreateCommandBuffer(),
					WorldTransformLookup = __Unity_Transforms_WorldTransform_RO_ComponentLookup,
					PartTypeLookup = __Bpsim_Parts_PartTypeValue_RO_ComponentLookup,
					PartTransformLookup = __Bpsim_Parts_PartTransform_RO_ComponentLookup,
					PartAspectLookup = new PartAspect.Lookup(ref base.CheckedStateRef, isReadOnly: true),
					RemoteLookup = GetBufferLookup<PartRemoteConnection>(isReadOnly: true),
					Parts = simulator.Unmanaged.Parts.AsArray(),
					ConnectionStrength = num * 24f
				}, base.Dependency);
				m_commandBufferSystem.AddJobHandleForProducer(base.Dependency);
			}
		}

		private void __AssignHandlesImpl(ref SystemState state)
		{
			__Unity_Transforms_WorldTransform_RO_ComponentLookup = state.GetComponentLookup<WorldTransform>(isReadOnly: true);
			__Bpsim_Parts_PartTypeValue_RO_ComponentLookup = state.GetComponentLookup<PartTypeValue>(isReadOnly: true);
			__Bpsim_Parts_PartTransform_RO_ComponentLookup = state.GetComponentLookup<PartTransform>(isReadOnly: true);
		}

		protected override void OnCreateForCompiler()
		{
			base.OnCreateForCompiler();
			__AssignHandlesImpl(ref base.CheckedStateRef);
		}

		[Preserve]
		public FrameJointSystem()
		{
		}
	}
}
