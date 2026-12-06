using System.Collections.Generic;
using Bpsim.Factions;
using Bpsim.Parts.Simulation;
using Unity.Entities;
using Unity.Mathematics;

namespace Bpsim.Parts.Gameplay
{
	public struct PartMarkerTeam : IComponentData
	{
		public int Component;
		public int Teams;
		public bool Diagonal;
	}
	internal static class MarkerTeams
	{
		private static readonly Dictionary<int, PartMarkerTeam> Teams = new Dictionary<int, PartMarkerTeam>();
		private static int s_lastPartCount = -1;
		private static int s_lastJointCount = -1;
		private static bool s_dirty = true;
		private static bool s_hasAnyMarker;

		internal static void MarkDirty()
		{
			s_dirty = true;
		}

		internal static void Reset()
		{
			Teams.Clear();
			s_lastPartCount = -1;
			s_lastJointCount = -1;
			s_dirty = true;
			s_hasAnyMarker = false;
		}

		internal static void Refresh()
		{
			var simulator = PartGameplayUtil.Simulator;
			var parts = simulator.Parts;
			int partCount = parts.Length;
			int jointCount = simulator.Joints.Length;
			if (!s_dirty && partCount == s_lastPartCount && (!s_hasAnyMarker || jointCount == s_lastJointCount)) return;

			Teams.Clear();
			var em = PartGameplayUtil.Em;
			var sys = PartManager.Instance?.System;
			if (sys == null) return;
			var typeLookup = sys.GetComponentLookup<PartTypeValue>(isReadOnly: true);
			var compLookup = sys.GetComponentLookup<PartConnectedComponent>(isReadOnly: true);
			var transformLookup = sys.GetComponentLookup<PartTransform>(isReadOnly: true);
			var markerLookup = sys.GetComponentLookup<PartMarkerTeam>(isReadOnly: false);
			bool previouslyTagged = false;
			for (int i = 0; i < partCount; i++)
			{
				Entity part = parts[i];
				if (!previouslyTagged && markerLookup.HasComponent(part)) previouslyTagged = true;
				if (!typeLookup.TryGetComponent(part, out PartTypeValue ptv)) continue;
				if (!FactionRules.IsMarker(ptv.Value)) continue;
				int component = compLookup.TryGetComponent(part, out var cc) ? cc.Index : -1;
				int rotation = transformLookup.TryGetComponent(part, out var pt) ? pt.Rotation : 0;
				Teams.TryGetValue(component, out var team);
				team.Component = component;
				team.Teams |= FactionRules.TeamMask(rotation);
				team.Diagonal |= rotation >= 4;
				Teams[component] = team;
			}
			if (Teams.Count == 0 && !previouslyTagged)
			{
				s_hasAnyMarker = false;
				s_lastPartCount = partCount;
				s_lastJointCount = jointCount;
				s_dirty = false;
				return;
			}
			s_hasAnyMarker = true;
			using (var ecb = new EntityCommandBuffer(Unity.Collections.Allocator.Temp))
			{
				bool anyAdded = false;
				for (int i = 0; i < partCount; i++)
				{
					Entity part = parts[i];
					if (!typeLookup.HasComponent(part)) continue;
					int component = compLookup.TryGetComponent(part, out var cc) ? cc.Index : -1;
					Teams.TryGetValue(component, out var team);
					team.Component = component;
					if (markerLookup.TryGetComponent(part, out PartMarkerTeam current))
					{
						if (current.Component != team.Component || current.Teams != team.Teams || current.Diagonal != team.Diagonal)
							markerLookup[part] = team;
					}
					else
					{
						ecb.AddComponent(part, team);
						anyAdded = true;
					}
				}
				if (anyAdded) ecb.Playback(em);
			}
			if (MegaStructure.Active && em.Exists(MegaStructure.Body) && parts.Length > 0)
			{
				Teams.TryGetValue(PartGameplayUtil.ConnectedComponent(parts[0]), out var team);
				if (em.HasComponent<PartMarkerTeam>(MegaStructure.Body))
				{
					PartMarkerTeam current = em.GetComponentData<PartMarkerTeam>(MegaStructure.Body);
					if (current.Component != team.Component || current.Teams != team.Teams || current.Diagonal != team.Diagonal)
						em.SetComponentData(MegaStructure.Body, team);
				}
				else em.AddComponentData(MegaStructure.Body, team);
			}
			s_lastPartCount = partCount;
			s_lastJointCount = jointCount;
			s_dirty = false;
		}
		internal static bool SameTeam(Entity a, Entity b)
		{
			int ca = PartGameplayUtil.ConnectedComponent(a), cb = PartGameplayUtil.ConnectedComponent(b);
			Teams.TryGetValue(ca, out var ta); Teams.TryGetValue(cb, out var tb);
			return FactionRules.SameTeam(ca, ta.Teams, cb, tb.Teams);
		}
	}
}
