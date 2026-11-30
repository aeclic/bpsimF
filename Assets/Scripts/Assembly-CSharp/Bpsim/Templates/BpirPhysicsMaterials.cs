using UnityEngine;

namespace Bpsim.Templates
{
	internal static class BpirPhysicsMaterials
	{
		private const string ResourceFolder = "BpirPhysics";
		private static PhysicMaterial[] s_materials;

		internal static PhysicMaterial Ground => Resources.Load<PhysicMaterial>(ResourceFolder + "/Ground_PhysMat");
		internal static PhysicMaterial HingePlate => Resources.Load<PhysicMaterial>(ResourceFolder + "/HingePlate_PhysMat");

		internal static PhysicMaterial Find(ColliderTemplate template)
		{
			if (s_materials == null)
				s_materials = Resources.LoadAll<PhysicMaterial>(ResourceFolder);

			foreach (PhysicMaterial material in s_materials)
			{
				if (material.dynamicFriction == template.DynamicFriction &&
					material.staticFriction == template.StaticFriction &&
					material.bounciness == template.Bounciness &&
					material.frictionCombine == template.FrictionCombine &&
					material.bounceCombine == template.BounceCombine)
					return material;
			}
			return null;
		}
	}
}
