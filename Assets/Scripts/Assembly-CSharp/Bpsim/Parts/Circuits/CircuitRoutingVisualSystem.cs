using Bpsim.Rendering;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;

namespace Bpsim.Parts.Circuits
{
    internal struct CircuitVisualNode : IComponentData
    {
        // 0 fixed X, 1 fixed Y, 2 interface sprite.
        public byte Kind;
        public int AppliedMode;
    }

    [UpdateInGroup(typeof(TransformSystemGroup))]
    [UpdateAfter(typeof(PartTransformSystem))]
    internal partial class CircuitRoutingVisualSystem : SystemBase
    {
        private EntityQuery query;
        private ComponentLookup<Parent> m_parentLookup;
        private ComponentLookup<CircuitPart> m_circuitPartLookup;
        private ComponentLookup<PartTransform> m_partTransformLookup;
        private ComponentLookup<CircuitVisualNode> m_nodeLookup;
        private int m_lastSimCount = -1;
        private int m_lastSimOrder = -1;

        protected override void OnCreate()
        {
            query = GetEntityQuery(ComponentType.ReadWrite<CircuitVisualNode>(), ComponentType.ReadOnly<Parent>());
            m_parentLookup = GetComponentLookup<Parent>(isReadOnly: true);
            m_circuitPartLookup = GetComponentLookup<CircuitPart>(isReadOnly: true);
            m_partTransformLookup = GetComponentLookup<PartTransform>(isReadOnly: true);
            m_nodeLookup = GetComponentLookup<CircuitVisualNode>(isReadOnly: false);
        }

        protected override void OnUpdate()
        {
            if (SpriteManager.Instance == null || query.IsEmptyIgnoreFilter) return;
            bool simulating = PartManager.Instance != null && PartManager.Instance.IsSimulating;
            if (simulating)
            {
                int count = query.CalculateEntityCount();
                int order = query.GetCombinedComponentOrderVersion();
                if (count == m_lastSimCount && order == m_lastSimOrder) return;
                m_lastSimCount = count;
                m_lastSimOrder = order;
            }
            else
            {
                m_lastSimCount = -1;
                m_lastSimOrder = -1;
            }

            m_parentLookup.Update(ref CheckedStateRef);
            m_circuitPartLookup.Update(ref CheckedStateRef);
            m_partTransformLookup.Update(ref CheckedStateRef);
            m_nodeLookup.Update(ref CheckedStateRef);

            using var nodes = query.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < nodes.Length; i++)
            {
                Entity node = nodes[i];
                if (!m_parentLookup.TryGetComponent(node, out Parent parent)) continue;
                Entity root = parent.Value;
                if (!m_circuitPartLookup.TryGetComponent(root, out CircuitPart data)
                    || !m_partTransformLookup.TryGetComponent(root, out PartTransform pt)) continue;
                CircuitVisualNode marker = m_nodeLookup[node];
                int rawMode = pt.Rotation;
                int mode = CircuitPart.NormalizeRotation(data.Index, rawMode);
                if (marker.AppliedMode == rawMode || marker.AppliedMode == mode) continue;

                bool visible = true;
                float angle = 0;
                string sprite;
                if (marker.Kind < 2)
                {
                    visible = marker.Kind == 0 || mode == 6;
                    angle = marker.Kind == 1 ? 90 : mode <= 1 ? mode * 90 : mode <= 5 ? (mode - 2) * 90 : 0;
                    sprite = "Wire2_Sprite_" + (marker.Kind == 0 && mode >= 2 && mode <= 5 ? 2 : 1);
                }
                else
                {
                    angle = mode == 2 || mode == 4 ? 90 : 0;
                    int variant = (mode == 0 ? 0 : mode <= 2 ? 2 : 4) + (data.Index == 39 ? 1 : 0);
                    sprite = "Interface" + (variant + 1) + "_Sprite";
                }
                if (EntityManager.HasComponent<LocalTransform>(node))
                {
                    var t = EntityManager.GetComponentData<LocalTransform>(node);
                    t.Rotation = quaternion.RotateZ(math.radians(angle));
                    EntityManager.SetComponentData(node, t);
                }
                if (EntityManager.HasComponent<SpriteID>(node) && SpriteManager.Instance.TryGetID(sprite, out int id))
                    EntityManager.SetComponentData(node, new SpriteID { Value = id });
                bool hidden = EntityManager.HasComponent<DisableRendering>(node);
                if (visible && hidden)
                {
                    EntityManager.RemoveComponent<DisableRendering>(node);
                    m_parentLookup.Update(ref CheckedStateRef);
                    m_circuitPartLookup.Update(ref CheckedStateRef);
                    m_partTransformLookup.Update(ref CheckedStateRef);
                    m_nodeLookup.Update(ref CheckedStateRef);
                }
                else if (!visible && !hidden)
                {
                    EntityManager.AddComponent<DisableRendering>(node);
                    m_parentLookup.Update(ref CheckedStateRef);
                    m_circuitPartLookup.Update(ref CheckedStateRef);
                    m_partTransformLookup.Update(ref CheckedStateRef);
                    m_nodeLookup.Update(ref CheckedStateRef);
                }
                marker.AppliedMode = mode;
                m_nodeLookup[node] = marker;
            }
        }
    }
}
