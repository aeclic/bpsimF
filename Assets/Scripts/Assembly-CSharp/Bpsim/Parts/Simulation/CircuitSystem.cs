using System;
using System.Collections.Generic;
using Bpsim.Parts.Circuits;
using Bpsim.Parts.Gameplay;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Rendering;
using Unity.Transforms;

namespace Bpsim.Parts.Simulation
{
    /// <summary>BPLE's persistent circuit graph, stepped at 50 Hz, bridged to ECS parts and physics.</summary>
    [UpdateInGroup(typeof(PartSimulationSystemGroup))]
    [UpdateAfter(typeof(CircuitPressureSystem))]
    internal partial class CircuitSystem : SystemBase
    {
        private sealed class Entry
        {
            public Entity Entity;
            public CircuitDevice Device;
            public PartTransform Grid;
            public byte Layer;
            public int Seen, Channel, Component;
            public float3 Position, Right, Up;
            public bool VisualInitialized, LastClosed, LastInvalid;
            public byte LastBurnedPorts;
            public float Brightness = -1;
            public CircuitPart LastWrittenData;
            public bool HasWrittenData;
            public bool NeedsSpatialPose;
            public bool NeedsBasis;
        }
        private struct InterfacePose
        {
            public int EntryIndex;
            public int EntityIndex;
            public float2 Position;
            public float2 Right;
            public float2 Up;
            public byte Layer;
            public byte ActivePorts;
        }

#if !UNITY_ANDROID || UNITY_EDITOR
        [BurstCompile]
#endif
        private struct BuildInterfaceGridJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<InterfacePose> Poses;
            public NativeParallelMultiHashMap<long, int>.ParallelWriter Grid;

            private static long PackCell(int cx, int cy, int layer)
                => (((long)cx & 0x3FFFFFFL) << 38) | (((long)cy & 0x3FFFFFFL) << 12) | ((long)(layer + 1) & 0xFFFL);

            public void Execute(int i)
            {
                InterfacePose p = Poses[i];
                int cx = (int)math.floor(p.Position.x);
                int cy = (int)math.floor(p.Position.y);
                Grid.Add(PackCell(cx, cy, p.Layer), i);
            }
        }

#if !UNITY_ANDROID || UNITY_EDITOR
        [BurstCompile]
#endif
        private struct FindInterfacePairsJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<InterfacePose> Poses;
            [ReadOnly] public NativeParallelMultiHashMap<long, int> Grid;
            [ReadOnly] public NativeParallelHashSet<long> JointPairs;
            public NativeList<int4>.ParallelWriter OutputPairs;

            private static long PackCell(int cx, int cy, int layer)
                => (((long)cx & 0x3FFFFFFL) << 38) | (((long)cy & 0x3FFFFFFL) << 12) | ((long)(layer + 1) & 0xFFFL);

            private static long PackPair(int a, int b) => ((long)a << 32) | (uint)b;

            private static int Facing(float2 right, float2 up, float2 delta)
            {
                float r = math.dot(delta, right);
                float u = math.dot(delta, up);
                if (math.abs(r) > 0.8f && math.abs(u) < 0.2f) return r > 0f ? 0 : 2;
                if (math.abs(u) > 0.8f && math.abs(r) < 0.2f) return u > 0f ? 1 : 3;
                return -1;
            }

            public void Execute(int i)
            {
                InterfacePose a = Poses[i];
                int cx = (int)math.floor(a.Position.x);
                int cy = (int)math.floor(a.Position.y);
                int layer = a.Layer;
                for (int ox = -1; ox <= 1; ox++)
                {
                    for (int oy = -1; oy <= 1; oy++)
                    {
                        long key = PackCell(cx + ox, cy + oy, layer);
                        if (!Grid.TryGetFirstValue(key, out int j, out var it)) continue;
                        do
                        {
                            InterfacePose b = Poses[j];
                            if (b.EntityIndex <= a.EntityIndex) continue;
                            float2 delta = b.Position - a.Position;
                            float d2 = math.lengthsq(delta);
                            if (d2 > 1.21f || d2 < 0.64f) continue;
                            if (JointPairs.Contains(PackPair(a.EntityIndex, b.EntityIndex))) continue;
                            int da = Facing(a.Right, a.Up, delta);
                            int db = Facing(b.Right, b.Up, -delta);
                            if (da < 0 || db < 0) continue;
                            if ((a.ActivePorts & (1 << da)) == 0 || (b.ActivePorts & (1 << db)) == 0) continue;
                            OutputPairs.AddNoResize(new int4(a.EntryIndex, b.EntryIndex, da, db));
                        }
                        while (Grid.TryGetNextValue(out j, ref it));
                    }
                }
            }
        }

        private struct Int4Comparer : IComparer<int4>
        {
            public int Compare(int4 a, int4 b)
            {
                int c = a.x.CompareTo(b.x);
                if (c != 0) return c;
                c = a.y.CompareTo(b.y);
                if (c != 0) return c;
                c = a.z.CompareTo(b.z);
                return c != 0 ? c : a.w.CompareTo(b.w);
            }
        }

        private NativeParallelHashSet<long> m_nativeJointPairs;
        private NativeList<InterfacePose> m_interfacePoses;
        private NativeList<int4> m_interfacePairs;
        private NativeParallelMultiHashMap<long, int> m_interfaceGrid;

        private struct Connection : IEquatable<Connection>
        {
            public Entry A, B;
            public int X, Y;
            public bool Extra;
            public bool Equals(Connection c) => A == c.A && B == c.B && X == c.X && Y == c.Y && Extra == c.Extra;
        }
        // Reuse buckets even when every part moves to a different spatial cell; packed long keys avoid int3 hashing overhead.
        private sealed class SpatialIndex
        {
            private readonly Dictionary<long, int> map = new Dictionary<long, int>(256);
            private readonly List<List<Entry>> buckets = new List<List<Entry>>(256);
            private int used;
            public void Clear() { for (int i=0;i<used;i++) buckets[i].Clear(); used=0; map.Clear(); }
            public void Add(long key, Entry e)
            {
                if (!map.TryGetValue(key, out int i))
                { i=used++; if (i==buckets.Count) buckets.Add(new List<Entry>(4)); map.Add(key,i); }
                buckets[i].Add(e);
            }
            public List<Entry> Get(long key) => map.TryGetValue(key,out int i) ? buckets[i] : null;
        }
        private EntityQuery query, jointQuery;
        private ComponentLookup<CircuitPart> m_circuitPartLookup;
        private ComponentLookup<PartTransform> m_partTransformLookup;
        private ComponentLookup<PartBuildLayer> m_layerLookup;
        private ComponentLookup<LocalTransform> m_localTransformLookup;
        private ComponentLookup<Parent> m_parentLookup;
        private ComponentLookup<PartConnectedComponent> m_connectedLookup;
        private ComponentLookup<PartContainerValue> m_containerLookup;
        private ComponentLookup<ColoredFrame> m_coloredFrameLookup;
        private ComponentLookup<PartTypeValue> m_partTypeLookup;
        private ComponentLookup<ContainedPart> m_containedPartLookup;
        private ComponentLookup<PhysicsConstrainedBodyPair> m_pairLookup;
        private ComponentLookup<MegaPartOffset> m_megaOffsetLookup;
        private ComponentLookup<PhysicsMass> m_massLookup;
        private ComponentLookup<PhysicsVelocity> m_velocityLookup;
        private BufferLookup<LinkedEntityGroup> m_linkedGroupLookup;

        private PartSimulator session;
        private readonly CircuitNetwork network = new CircuitNetwork();
        private readonly Dictionary<Entity, Entry> byEntity = new Dictionary<Entity, Entry>();
        private readonly List<Entry> entries = new List<Entry>();
        private readonly List<Entry> interfaceEntries = new List<Entry>();
        private readonly List<Entry> senderEntries = new List<Entry>();
        private readonly List<Entry> receiverEntries = new List<Entry>();
        private readonly List<Entry> fieldSourceEntries = new List<Entry>();
        private readonly List<Entry> magneticTargetEntries = new List<Entry>();
        private readonly List<Connection> fixedConnections = new List<Connection>();
        private readonly List<Connection> desired = new List<Connection>();
        private readonly List<Connection> connected = new List<Connection>();
        private readonly HashSet<long> jointPairKeys = new HashSet<long>();
        private readonly List<Entity> pendingTriggers = new List<Entity>();
        private readonly SpatialIndex interfaces = new SpatialIndex(), senders = new SpatialIndex();
        private readonly SpatialIndex charges = new SpatialIndex(), magneticTargets = new SpatialIndex();
        private int revision, jointCount = -1, megaCount = -1;
        private int jointOrder;
        private double elapsed;
        public static int LastElementCount, LastNodeCount, LastUnknownCount;
        public static string Stats() => "circuit: elements="+LastElementCount+" nodes="+LastNodeCount+" unknowns="+LastUnknownCount;

        private static long PackPair(Entity a, Entity b) => ((long)a.Index << 32) | (uint)b.Index;
        private static long PackCell(int cx, int cy, int tag) => (((long)cx & 0x3FFFFFFL) << 38) | (((long)cy & 0x3FFFFFFL) << 12) | ((long)(tag + 1) & 0xFFFL);

        private static bool CircuitPartEquals(in CircuitPart a, in CircuitPart b)
        {
            return a.Kind == b.Kind && a.Index == b.Index && a.Mode == b.Mode && a.DisplayValue == b.DisplayValue
                && a.Pressure == b.Pressure && a.Invalid == b.Invalid && a.SolveFailed == b.SolveFailed
                && a.BurnedPorts == b.BurnedPorts && a.Grounded1 == b.Grounded1 && a.Grounded2 == b.Grounded2
                && a.TerminalMask == b.TerminalMask && a.Closed == b.Closed && a.ValueA == b.ValueA && a.ValueB == b.ValueB
                && a.Charge == b.Charge && a.Voltage1 == b.Voltage1 && a.Voltage2 == b.Voltage2 && a.Current == b.Current;
        }

        protected override void OnCreate()
        {
            query = GetEntityQuery(ComponentType.ReadWrite<CircuitPart>(),ComponentType.ReadOnly<PartTag>(),ComponentType.ReadOnly<PartTransform>());
            jointQuery = GetEntityQuery(ComponentType.ReadOnly<PhysicsConstrainedBodyPair>());
            m_circuitPartLookup = GetComponentLookup<CircuitPart>(isReadOnly: false);
            m_partTransformLookup = GetComponentLookup<PartTransform>(isReadOnly: true);
            m_layerLookup = GetComponentLookup<PartBuildLayer>(isReadOnly: true);
            m_localTransformLookup = GetComponentLookup<LocalTransform>(isReadOnly: true);
            m_parentLookup = GetComponentLookup<Parent>(isReadOnly: true);
            m_connectedLookup = GetComponentLookup<PartConnectedComponent>(isReadOnly: true);
            m_containerLookup = GetComponentLookup<PartContainerValue>(isReadOnly: true);
            m_coloredFrameLookup = GetComponentLookup<ColoredFrame>(isReadOnly: true);
            m_partTypeLookup = GetComponentLookup<PartTypeValue>(isReadOnly: true);
            m_containedPartLookup = GetComponentLookup<ContainedPart>(isReadOnly: true);
            m_pairLookup = GetComponentLookup<PhysicsConstrainedBodyPair>(isReadOnly: true);
            m_megaOffsetLookup = GetComponentLookup<MegaPartOffset>(isReadOnly: true);
            m_massLookup = GetComponentLookup<PhysicsMass>(isReadOnly: true);
            m_velocityLookup = GetComponentLookup<PhysicsVelocity>(isReadOnly: false);
            m_linkedGroupLookup = GetBufferLookup<LinkedEntityGroup>(isReadOnly: true);
            m_nativeJointPairs = new NativeParallelHashSet<long>(256, Allocator.Persistent);
            m_interfacePoses = new NativeList<InterfacePose>(256, Allocator.Persistent);
            m_interfacePairs = new NativeList<int4>(256, Allocator.Persistent);
            m_interfaceGrid = new NativeParallelMultiHashMap<long, int>(512, Allocator.Persistent);
        }
        private void UpdateLookups()
        {
            m_circuitPartLookup.Update(ref CheckedStateRef);
            m_partTransformLookup.Update(ref CheckedStateRef);
            m_layerLookup.Update(ref CheckedStateRef);
            m_localTransformLookup.Update(ref CheckedStateRef);
            m_parentLookup.Update(ref CheckedStateRef);
            m_connectedLookup.Update(ref CheckedStateRef);
            m_containerLookup.Update(ref CheckedStateRef);
            m_coloredFrameLookup.Update(ref CheckedStateRef);
            m_partTypeLookup.Update(ref CheckedStateRef);
            m_containedPartLookup.Update(ref CheckedStateRef);
            m_pairLookup.Update(ref CheckedStateRef);
            m_megaOffsetLookup.Update(ref CheckedStateRef);
            m_massLookup.Update(ref CheckedStateRef);
            m_velocityLookup.Update(ref CheckedStateRef);
            m_linkedGroupLookup.Update(ref CheckedStateRef);
        }
        private void Reset()
        {
            network.Clear(); byEntity.Clear(); entries.Clear();
            interfaceEntries.Clear(); senderEntries.Clear(); receiverEntries.Clear();
            fieldSourceEntries.Clear(); magneticTargetEntries.Clear();
            fixedConnections.Clear(); desired.Clear(); connected.Clear();
            jointPairKeys.Clear(); pendingTriggers.Clear();
            interfaces.Clear(); senders.Clear(); charges.Clear(); magneticTargets.Clear();
            CircuitReadouts.Clear(); jointCount=-1; megaCount=-1; elapsed=0;
            LastElementCount=LastNodeCount=LastUnknownCount=0;
        }
        protected override void OnDestroy()
        {
            Reset();
            if (m_nativeJointPairs.IsCreated) m_nativeJointPairs.Dispose();
            if (m_interfacePoses.IsCreated) m_interfacePoses.Dispose();
            if (m_interfacePairs.IsCreated) m_interfacePairs.Dispose();
            if (m_interfaceGrid.IsCreated) m_interfaceGrid.Dispose();
        }
        protected override void OnUpdate()
        {
            var manager=PartManager.Instance;
            if (manager==null || !manager.IsSimulating || manager.PartSimulator==null)
            {
                if (session!=null) { Reset(); session=null; }
                return;
            }
            if (session!=manager.PartSimulator) { Reset(); session=manager.PartSimulator; }
            float dt=World.Time.DeltaTime;
            if (!(dt>0)) return;
            if (query.IsEmptyIgnoreFilter)
            {
                if (entries.Count > 0) Reset();
                return;
            }
            UpdateLookups();
            bool changed=Collect();
            if(entries.Count==0) return;
            int order=jointQuery.GetCombinedComponentOrderVersion();
            int count=session.Unmanaged.Joints.Length, mega=MegaStructure.PartCount;
            bool fixedChanged = false;
            if (changed || count!=jointCount || order!=jointOrder || mega!=megaCount)
            { BuildFixedConnections(); jointCount=count; jointOrder=order; megaCount=mega; fixedChanged=true; }
            BuildConnections(fixedChanged);
            elapsed+=dt;
            // Preserve elapsed simulation time for charging and delays at any physics timestep.
            while (elapsed>=0.02-1e-8)
            {
                elapsed-=0.02;
                int failed=0;for(int i=0;i<entries.Count;i++)failed+=entries[i].Device.DisconnectedPorts;
                network.Step(0.02);
                int nowFailed=0;for(int i=0;i<entries.Count;i++)nowFailed+=entries[i].Device.DisconnectedPorts;
                if(nowFailed!=failed)BuildConnections(true);
                for (int i=0;i<entries.Count;i++) if (entries[i].Device.Triggered) QueueTriggers(entries[i]);
                if(pendingTriggers.Count!=0)
                {
                    WriteBack(false); DispatchTriggers();
                    UpdateLookups();
                    // A trigger may toggle a source/switch. Preserve that change before writing results.
                    for (int i=0;i<entries.Count;i++)
                        if (m_circuitPartLookup.TryGetComponent(entries[i].Entity, out var refreshed))
                            entries[i].Device.Data = refreshed;
                }
            }
            ApplyFields(dt); WriteBack(true);
            LastElementCount=network.ElementCount;
            LastNodeCount=network.NodeCount; LastUnknownCount=network.UnknownCount;
        }
        private bool Collect()
        {
            revision++;
            bool changed=false;
            using var parts=query.ToEntityArray(Allocator.Temp);
            for(int i=0;i<parts.Length;i++)
            {
                Entity entity=parts[i];
                var data=m_circuitPartLookup[entity];
                var grid=m_partTransformLookup[entity];
                byte layer=m_layerLookup.TryGetComponent(entity, out var buildLayer) ? buildLayer.Value : PartBuildLayer.MinLayer;
                if (!byEntity.TryGetValue(entity,out Entry e))
                {
                    if (!changed) network.DisconnectAll(); changed=true;
                    e=new Entry { Entity=entity }; entries.Add(e); byEntity.Add(entity,e);
                }
                if(e.Device==null || e.Device.Data.Mode!=data.Mode || e.Device.Data.Index!=data.Index || e.Device.Rotation!=grid.Rotation || e.Device.Flipped!=grid.Flipped)
                {
                    if (!changed) network.DisconnectAll(); changed=true;
                    e.Device=new CircuitDevice(data,grid.Rotation,grid.Flipped);
                    e.HasWrittenData = false;
                    e.NeedsBasis = data.Kind == CircuitKind.Interface || data.Index == 2 || data.Index == 3 || data.Index == 39;
                    e.NeedsSpatialPose = e.NeedsBasis || data.Index == 40 || data.Index == 41
                        || data.Kind == CircuitKind.PointCharge || data.Kind == CircuitKind.ElectricField || data.Kind == CircuitKind.MagneticField
                        || data.IsIndicator || data.Kind == CircuitKind.DigitalDisplay;
                }
                else e.Device.Data=data;
                if(e.Grid.X!=grid.X || e.Grid.Y!=grid.Y || e.Layer!=layer) changed=true;
                e.Grid=grid; e.Layer=layer; e.Seen=revision;
                if (e.NeedsSpatialPose)
                {
                    if (m_localTransformLookup.TryGetComponent(entity, out var lt) && !m_parentLookup.HasComponent(entity))
                    {
                        e.Position = lt.Position;
                        if (e.NeedsBasis)
                        {
                            int mode=data.Index==1||data.Index==3||data.Kind==CircuitKind.Interface?0:grid.Rotation%4;
                            quaternion basis = mode == 0 ? lt.Rotation : math.mul(lt.Rotation,quaternion.RotateZ(-mode*math.PI*0.5f));
                            e.Right=math.mul(basis,new float3(1,0,0)); e.Up=math.mul(basis,new float3(0,1,0));
                        }
                    }
                    else
                    {
                        e.Position=PartGameplayUtil.Position(entity);
                        if (e.NeedsBasis)
                        {
                            quaternion rotation=PartGameplayUtil.Rotation(entity);
                            int mode=data.Index==1||data.Index==3||data.Kind==CircuitKind.Interface?0:grid.Rotation%4;
                            quaternion basis = mode == 0 ? rotation : math.mul(rotation,quaternion.RotateZ(-mode*math.PI*0.5f));
                            e.Right=math.mul(basis,new float3(1,0,0)); e.Up=math.mul(basis,new float3(0,1,0));
                        }
                    }
                }
                e.Component = m_connectedLookup.TryGetComponent(entity, out var comp) ? comp.Index : -1;
                if (data.Index == 40 || data.Index == 41)
                {
                    int channel=Channel(entity); if(e.Channel!=channel) changed=true; e.Channel=channel;
                }
                else e.Channel = -1;
                if (data.Kind==CircuitKind.PressureSensor)
                {
                    CircuitPressureSetup.EnableEvents(entity);
                    UpdateLookups();
                }
            }
            for(int i=entries.Count-1;i>=0;i--) if(entries[i].Seen!=revision)
            {
                if (!changed) network.DisconnectAll(); changed=true;
                CircuitReadouts.Remove(entries[i].Entity); byEntity.Remove(entries[i].Entity); entries.RemoveAt(i);
            }
            if(changed)
            {
                network.DisconnectAll(); network.Devices.Clear();
                interfaceEntries.Clear(); senderEntries.Clear(); receiverEntries.Clear();
                fieldSourceEntries.Clear(); magneticTargetEntries.Clear();
                for(int i=0;i<entries.Count;i++)
                {
                    Entry e = entries[i];
                    network.Devices.Add(e.Device);
                    var d = e.Device.Data;
                    if (d.Kind == CircuitKind.Interface) interfaceEntries.Add(e);
                    else if (d.Index == 40) senderEntries.Add(e);
                    else if (d.Index == 41) receiverEntries.Add(e);
                    if (d.Kind == CircuitKind.PointCharge || d.Kind == CircuitKind.ElectricField || d.Kind == CircuitKind.MagneticField)
                        fieldSourceEntries.Add(e);
                    if (d.Kind == CircuitKind.PointCharge || d.Index == 2 || d.Index == 3 || d.Index == 39)
                        magneticTargetEntries.Add(e);
                }
                network.RefreshElements(); connected.Clear();
            }
            return changed;
        }
        private int Channel(Entity entity)
        {
            if(!m_containerLookup.TryGetComponent(entity, out var containerVal)) return -1;
            Entity container=containerVal.Value;
            return m_coloredFrameLookup.HasComponent(container) && m_partTypeLookup.TryGetComponent(container, out var pt)
                ? pt.Index : -1;
        }
        private Entity At(int x,int y,byte layer)
        {
            if(!session.Unmanaged.PartMap.TryGet(x,y,layer,out var info)) return Entity.Null;
            Entity part=info.Part;
            if(part==Entity.Null && m_containedPartLookup.TryGetComponent(info.PartContainer, out var contained))
                part=contained.Value;
            return part!=Entity.Null && EntityManager.Exists(part)?part:Entity.Null;
        }
        private static int2 Offset(int d) => d==0?new int2(1,0):d==1?new int2(0,1):d==2?new int2(-1,0):new int2(0,-1);
        private void BuildFixedConnections()
        {
            fixedConnections.Clear(); jointPairKeys.Clear();
            m_nativeJointPairs.Clear();
            var joints=session.Unmanaged.Joints;
            for(int i=0;i<joints.Length;i++)
            {
                if(m_pairLookup.TryGetComponent(joints[i], out var p))
                {
                    if(byEntity.ContainsKey(p.EntityA)&&byEntity.ContainsKey(p.EntityB))
                    {
                        long ab = PackPair(p.EntityA,p.EntityB);
                        long ba = PackPair(p.EntityB,p.EntityA);
                        jointPairKeys.Add(ab); jointPairKeys.Add(ba);
                        if (m_nativeJointPairs.Capacity < jointPairKeys.Count + 4)
                            m_nativeJointPairs.Capacity = math.max(256, jointPairKeys.Count * 2);
                        m_nativeJointPairs.Add(ab); m_nativeJointPairs.Add(ba);
                    }
                }
            }
            bool megaActive = MegaStructure.Active;
            for(int i=0;i<entries.Count;i++)
            {
                Entry a=entries[i];
                for(int d=0;d<4;d++)
                {
                    if(a.Device.Ports[d]==null) continue;
                    int2 o=Offset(d); Entity other=At(a.Grid.X+o.x,a.Grid.Y+o.y,a.Layer);
                    if(other.Index<=a.Entity.Index || !byEntity.TryGetValue(other,out Entry b) || b.Device.Ports[(d+2)%4]==null) continue;
                    bool welded=megaActive && m_megaOffsetLookup.HasComponent(a.Entity)&&m_megaOffsetLookup.HasComponent(b.Entity)&&a.Component==b.Component;
                    if(jointPairKeys.Contains(PackPair(a.Entity,b.Entity)) || welded)
                        fixedConnections.Add(new Connection { A=a,B=b,X=d,Y=(d+2)%4 });
                }
            }
        }
        private void BuildConnections(bool fixedChanged)
        {
            // Fast exit: when there are no Interface or wireless parts, connections only change when fixed topology/failures change.
            if (!fixedChanged && interfaceEntries.Count == 0 && receiverEntries.Count == 0)
            {
                return;
            }
            desired.Clear();
            for(int i=0;i<fixedConnections.Count;i++)
            {
                var c=fixedConnections[i]; if(!FailedPort(c.A,c.X)&&!FailedPort(c.B,c.Y)) desired.Add(c);
            }
            if (interfaceEntries.Count > 1)
            {
                m_interfacePoses.Clear();
                if (m_interfacePoses.Capacity < interfaceEntries.Count)
                    m_interfacePoses.Capacity = interfaceEntries.Count;
                for (int i = 0; i < interfaceEntries.Count; i++)
                {
                    Entry e = interfaceEntries[i];
                    if (Failed(e)) continue;
                    byte activePorts = (byte)(e.Device.Data.TerminalMask & ~e.Device.DisconnectedPorts);
                    if (activePorts == 0) continue;
                    m_interfacePoses.Add(new InterfacePose
                    {
                        EntryIndex = i,
                        EntityIndex = e.Entity.Index,
                        Position = e.Position.xy,
                        Right = e.Right.xy,
                        Up = e.Up.xy,
                        Layer = e.Layer,
                        ActivePorts = activePorts
                    });
                }
                int poseCount = m_interfacePoses.Length;
                if (poseCount > 1)
                {
                    m_interfacePairs.Clear();
                    // Each interface has at most 4 ports, so poseCount * 4 is a strict upper bound for AddNoResize.
                    int maxPairs = math.max(256, poseCount * 4);
                    if (m_interfacePairs.Capacity < maxPairs) m_interfacePairs.Capacity = maxPairs;
                    m_interfaceGrid.Clear();
                    if (m_interfaceGrid.Capacity < poseCount * 2) m_interfaceGrid.Capacity = poseCount * 2;

                    var posesArr = m_interfacePoses.AsArray();
                    var buildHandle = new BuildInterfaceGridJob
                    {
                        Poses = posesArr,
                        Grid = m_interfaceGrid.AsParallelWriter()
                    }.Schedule(poseCount, 128);
                    new FindInterfacePairsJob
                    {
                        Poses = posesArr,
                        Grid = m_interfaceGrid,
                        JointPairs = m_nativeJointPairs,
                        OutputPairs = m_interfacePairs.AsParallelWriter()
                    }.Schedule(poseCount, 64, buildHandle).Complete();

                    if (m_interfacePairs.Length > 1)
                    {
                        m_interfacePairs.Sort(default(Int4Comparer));
                    }
                    for (int k = 0; k < m_interfacePairs.Length; k++)
                    {
                        int4 pair = m_interfacePairs[k];
                        desired.Add(new Connection
                        {
                            A = interfaceEntries[pair.x],
                            B = interfaceEntries[pair.y],
                            X = pair.z,
                            Y = pair.w,
                            Extra = true
                        });
                    }
                }
            }
            if (receiverEntries.Count > 0 && senderEntries.Count > 0)
            {
                senders.Clear();
                for(int i=0;i<senderEntries.Count;i++)
                {
                    Entry e=senderEntries[i];
                    if(Failed(e)) continue;
                    int cx = (int)math.floor(e.Position.x / 33f);
                    int cy = (int)math.floor(e.Position.y / 33f);
                    senders.Add(PackCell(cx, cy, e.Channel), e);
                }
                for(int i=0;i<receiverEntries.Count;i++)
                {
                    Entry a=receiverEntries[i];
                    if(Failed(a)) continue;
                    Entry nearest=null; float best=33*33;
                    int cx = (int)math.floor(a.Position.x / 33f);
                    int cy = (int)math.floor(a.Position.y / 33f);
                    int ch = a.Channel;
                    for(int x=-1;x<=1;x++) for(int y=-1;y<=1;y++)
                    {
                        var bucket=senders.Get(PackCell(cx+x, cy+y, ch)); if(bucket==null) continue;
                        for(int j=0;j<bucket.Count;j++)
                        {
                            Entry b=bucket[j]; float distance=math.distancesq(a.Position.xy,b.Position.xy);
                            if(distance<best || (distance==best && (nearest==null||b.Entity.Index<nearest.Entity.Index))) {best=distance;nearest=b;}
                        }
                    }
                    if(nearest!=null)
                    {
                        double distance=System.Math.Max(System.Math.Sqrt(best)-1,0);
                        a.Device.WirelessResistance.Resistance=.1*distance*distance+.01;
                        desired.Add(new Connection { A=a,B=nearest,X=-1,Y=(nearest.Grid.Rotation+3)%4,Extra=true });
                    }
                }
            }
            bool changed=desired.Count!=connected.Count;
            if(!changed) for(int i=0;i<desired.Count;i++) if(!desired[i].Equals(connected[i])) {changed=true;break;}
            if(!changed) return;
            network.DisconnectAll(); connected.Clear();
            for(int i=0;i<desired.Count;i++)
            {
                var c=desired[i];
                network.Connect(c.X<0?c.A.Device.WirelessPort:c.Extra?c.A.Device.Tap(c.X):c.A.Device.Ports[c.X],
                    c.Extra?c.B.Device.Tap(c.Y):c.B.Device.Ports[c.Y]);
                connected.Add(c);
            }
        }
        private static bool Failed(Entry e) => e.Device.DisconnectedPorts!=0 && e.Device.DisconnectedPorts==e.Device.Data.TerminalMask;
        private static bool FailedPort(Entry e,int direction) => (e.Device.DisconnectedPorts&(1<<direction))!=0;
        private static int Facing(Entry e,float3 delta)
        {
            float right=math.dot(delta,e.Right),up=math.dot(delta,e.Up);
            if(math.abs(right)>.8f && math.abs(up)<.2f) return right>0?0:2;
            if(math.abs(up)>.8f && math.abs(right)<.2f) return up>0?1:3;
            return -1;
        }
        private void QueueTriggers(Entry e)
        {
            int2 o=Offset((e.Grid.Rotation%4+4)%4); int limit=e.Device.Data.Index==48?3:1;
            for(int distance=1;distance<=limit;distance++)
            {
                Entity target=At(e.Grid.X+o.x*distance,e.Grid.Y+o.y*distance,e.Layer);
                if(target==Entity.Null && session.Unmanaged.PartMap.TryGet(e.Grid.X+o.x*distance,e.Grid.Y+o.y*distance,e.Layer,out var p)) target=p.PartContainer;
                if(target!=Entity.Null&&EntityManager.Exists(target)&&PartGameplayUtil.ConnectedComponent(target)==e.Component) pendingTriggers.Add(target);
            }
        }
        private void DispatchTriggers()
        {
            for(int i=0;i<pendingTriggers.Count;i++) if(EntityManager.Exists(pendingTriggers[i])) PartSimulation.ProcessTouch(pendingTriggers[i]);
            pendingTriggers.Clear();
        }
        private void WriteBack(bool visuals)
        {
            for(int i=0;i<entries.Count;i++)
            {
                Entry e=entries[i];
                if(!m_circuitPartLookup.HasComponent(e.Entity)) continue;
                var data = e.Device.Data;
                if (!e.HasWrittenData || !CircuitPartEquals(in e.LastWrittenData, in data))
                {
                    m_circuitPartLookup[e.Entity] = data;
                    e.LastWrittenData = data;
                    e.HasWrittenData = true;
                }
                if(visuals)
                {
                    UpdateVisual(e);
                    if (data.IsIndicator || data.Kind == CircuitKind.DigitalDisplay)
                        CircuitReadouts.Update(e.Entity, data, e.Position);
                }
            }
        }
        private void UpdateVisual(Entry e)
        {
            CircuitPart data=e.Device.Data;
            if(data.Kind!=CircuitKind.Wire && data.Kind!=CircuitKind.Interface && data.Kind!=CircuitKind.IntegratedCircuit && data.Kind!=CircuitKind.Switch && data.Kind!=CircuitKind.Vcc && !Failed(e)) return;
            bool switches=data.Kind==CircuitKind.Switch||data.Kind==CircuitKind.Vcc;
            float brightness=data.Grounded1?(.3f+.7f*math.abs(data.Voltage1)/(math.abs(data.Voltage1)+1)):.6f;
            bool tint=data.Kind==CircuitKind.Wire||data.Kind==CircuitKind.Interface||data.Kind==CircuitKind.IntegratedCircuit||Failed(e);
            if(e.VisualInitialized && (!switches||e.LastClosed==data.Closed) && (!tint||math.abs(e.Brightness-brightness)<.01f)&&e.LastInvalid==data.Invalid&&e.LastBurnedPorts==data.BurnedPorts) return;
            if(!m_linkedGroupLookup.HasBuffer(e.Entity)) return;
            int length=m_linkedGroupLookup[e.Entity].Length;
            for(int i=0;i<length;i++)
            {
                Entity child=EntityManager.GetBuffer<LinkedEntityGroup>(e.Entity)[i].Value;
                if(tint&&EntityManager.HasComponent<MaterialColor>(child))
                {
                    bool invalid=data.Invalid;
                    if((data.Index==1||data.Index==3)&&e.Grid.Rotation%7==6&&EntityManager.HasComponent<CircuitVisualNode>(child))
                    {int mask=EntityManager.GetComponentData<CircuitVisualNode>(child).Kind==0?5:10;invalid=(data.BurnedPorts&mask)!=0;}
                    EntityManager.SetComponentData(child,new MaterialColor { Value=invalid?new float4(1,.3f,.3f,1):new float4(brightness,brightness,brightness,1) });
                }
                if(!switches||!EntityManager.HasComponent<SwitchVisual>(child)) continue;
                bool visible=EntityManager.GetComponentData<SwitchVisual>(child).Active==data.Closed;
                bool hidden=EntityManager.HasComponent<DisableRendering>(child);
                if(visible&&hidden) { EntityManager.RemoveComponent<DisableRendering>(child); UpdateLookups(); }
                else if(!visible&&!hidden) { EntityManager.AddComponent<DisableRendering>(child); UpdateLookups(); }
            }
            e.VisualInitialized=true;e.LastClosed=data.Closed;e.LastInvalid=data.Invalid;e.LastBurnedPorts=data.BurnedPorts;e.Brightness=brightness;
        }
        private float Charge(Entry e) => e.Device.Data.Closed?(e.Grid.Rotation%4==0?e.Device.Data.ValueA:-e.Device.Data.ValueA):0;
        private void ApplyFields(float dt)
        {
            if (fieldSourceEntries.Count == 0) return;
            charges.Clear(); magneticTargets.Clear();
            bool hasActiveCharge = false;
            for(int i=0;i<magneticTargetEntries.Count;i++)
            {
                Entry e=magneticTargetEntries[i]; var d=e.Device.Data;
                if(d.Kind==CircuitKind.PointCharge&&d.Closed)
                {
                    hasActiveCharge = true;
                    charges.Add(PackCell((int)math.floor(e.Position.x/64f),(int)math.floor(e.Position.y/64f),0),e);
                    magneticTargets.Add(PackCell((int)math.floor(e.Position.x/8f),(int)math.floor(e.Position.y/8f),0),e);
                }
                else if(d.Index==2||d.Index==3||d.Index==39)
                    magneticTargets.Add(PackCell((int)math.floor(e.Position.x/8f),(int)math.floor(e.Position.y/8f),0),e);
            }
            for(int i=0;i<fieldSourceEntries.Count;i++)
            {
                Entry a=fieldSourceEntries[i]; var data=a.Device.Data;
                if(!data.Closed) continue;
                if(data.Kind==CircuitKind.PointCharge)
                {
                    if (!hasActiveCharge) continue;
                    int cx = (int)math.floor(a.Position.x/64f), cy = (int)math.floor(a.Position.y/64f);
                    for(int x=-1;x<=1;x++) for(int y=-1;y<=1;y++)
                    {
                        var bucket=charges.Get(PackCell(cx+x,cy+y,0));if(bucket==null)continue;
                        for(int j=0;j<bucket.Count;j++)
                        {
                            Entry b=bucket[j]; if(b.Entity.Index<=a.Entity.Index)continue;
                            float3 delta=b.Position-a.Position;delta.z=0;float r2=math.lengthsq(delta);
                            if(r2>4096)continue;float r=math.max(math.sqrt(r2),1);
                            PairForce(a,b,1.5f*Charge(a)*Charge(b)*delta/(r*r*r),dt);
                        }
                    }
                }
                else if(data.Kind==CircuitKind.ElectricField||data.Kind==CircuitKind.MagneticField)
                {
                    int cx = (int)math.floor(a.Position.x/8f), cy = (int)math.floor(a.Position.y/8f);
                    for(int x=-1;x<=1;x++)for(int y=-1;y<=1;y++)
                    {
                        var bucket=magneticTargets.Get(PackCell(cx+x,cy+y,0));if(bucket==null)continue;
                        for(int j=0;j<bucket.Count;j++)
                        {
                            Entry b=bucket[j];float distance=math.distance(a.Position.xy,b.Position.xy);if(distance>8)continue;
                            float falloff=distance<=4?1:1/(distance-3); float3 force;
                            if(data.Kind==CircuitKind.ElectricField)
                            {
                                if(b.Device.Data.Kind!=CircuitKind.PointCharge)continue;
                                float3 up=math.mul(PhysicsRotation(a.Entity),new float3(0,1,0));
                                force=up*(data.ValueA*Charge(b)*falloff);
                            }
                            else
                            {
                                float field=(a.Grid.Rotation%4==0?-data.ValueA:a.Grid.Rotation%4==2?data.ValueA:0)*falloff;
                                if(b.Device.Data.Kind==CircuitKind.PointCharge)
                                {
                                    float3 v=PartGameplayUtil.LinearVelocity(b.Entity)-PartGameplayUtil.LinearVelocity(a.Entity);
                                    force=field*Charge(b)*new float3(-v.y,v.x,0);
                                }
                                else
                                {
                                    var currents=b.Device.Currents;
                                    force=field*(.5f*(float)(currents[0]-currents[2])*b.Up+.5f*(float)(currents[1]-currents[3])*b.Right);
                                }
                            }
                            if(math.all(math.isfinite(force))) PairForce(a,b,force,dt);
                        }
                    }
                }
            }
        }
        private void PairForce(Entry a,Entry b,float3 force,float dt)
        { Impulse(a.Entity,-force*dt,a.Position);Impulse(b.Entity,force*dt,b.Position); }
        private void Impulse(Entity entity,float3 impulse,float3 point)
        {
            if(!math.all(math.isfinite(impulse))||!m_massLookup.TryGetComponent(entity, out var mass)||!m_velocityLookup.TryGetComponent(entity, out var velocity))return;
            if(mass.InverseMass<=0)return;
            velocity.Linear+=impulse*mass.InverseMass;
            quaternion rotation=PhysicsRotation(entity);
            velocity.Angular+=math.rotate(math.inverse(math.mul(rotation,mass.Transform.rot)),math.cross(point-(PhysicsPosition(entity)+math.rotate(rotation,mass.CenterOfMass)),impulse))*mass.InverseInertia;
            m_velocityLookup[entity]=velocity;
        }
        // Physics writes root LocalTransform before the presentation transform systems.
        private float3 PhysicsPosition(Entity entity) => m_localTransformLookup.TryGetComponent(entity, out var lt)&&!m_parentLookup.HasComponent(entity)
            ?lt.Position:PartGameplayUtil.Position(entity);
        private quaternion PhysicsRotation(Entity entity) => m_localTransformLookup.TryGetComponent(entity, out var lt)&&!m_parentLookup.HasComponent(entity)
            ?lt.Rotation:PartGameplayUtil.Rotation(entity);
    }
}
