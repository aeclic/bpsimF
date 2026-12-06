using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Bpsim.Optimization.LevelOptimizer
{
	/// <summary>
	/// Lightweight GPU Instancing + Compute Frustum Culling renderer inspired by GPU Instancer Pro,
	/// built natively for Unity 2022.2 URP without Burst or 2022.3 dependencies.
	/// Automatically falls back to Graphics.DrawMeshInstanced when compute shaders are unavailable.
	/// </summary>
	public sealed class GpuIndirectPropRenderer : MonoBehaviour
	{
		[StructLayout(LayoutKind.Sequential)]
		public struct InstanceRecord
		{
			public Matrix4x4 ObjectToWorld;
			public Vector4 BoundsSphere; // xyz = world center, w = radius
			public Vector4 Color;
		}

		private const string CullingComputeResource = "Bpsim/LevelPropCulling";
		private const string IndirectShaderResource = "Bpsim/LevelProp_Indirect";
		private const int InstanceStride = 16 * 4 + 4 * 4 + 4 * 4; // 96 bytes

		private static ComputeShader s_cullingShader;
		private static Shader s_indirectShader;

		private Mesh m_mesh;
		private Material m_material;
		private bool m_ownsMaterial;
		private Bounds m_worldBounds;
		private float m_maxDrawDistanceSq;
		private int m_layer;

		private InstanceRecord[] m_cpuInstances;
		private Matrix4x4[] m_fallbackMatrices;
		private Vector4[] m_fallbackColors;
		private MaterialPropertyBlock m_fallbackBlock;

		private ComputeBuffer m_allBuffer;
		private ComputeBuffer m_visibleBuffer;
		private ComputeBuffer m_argsBuffer;
		private readonly uint[] m_args = new uint[5];
		private readonly Plane[] m_frustumPlanes = new Plane[6];
		private readonly Vector4[] m_frustumVectors = new Vector4[6];
		private bool m_useGpuIndirect;
		private int m_kernelId = -1;

		public int InstanceCount => m_cpuInstances != null ? m_cpuInstances.Length : 0;
		public bool UsingGpuComputeCulling => m_useGpuIndirect;

		public void Initialize(Mesh mesh, Material sourceMaterial, List<InstanceRecord> instances, float maxDrawDistance, int layer)
		{
			ReleaseBuffers();
			m_mesh = mesh;
			m_layer = layer;
			m_maxDrawDistanceSq = maxDrawDistance > 0f ? maxDrawDistance * maxDrawDistance : 0f;

			if (mesh == null || sourceMaterial == null || instances == null || instances.Count == 0)
			{
				m_cpuInstances = null;
				return;
			}

			m_cpuInstances = instances.ToArray();
			ComputeAggregateBounds();

			bool canCompute = SystemInfo.supportsComputeShaders
				&& SystemInfo.supportsInstancing
				&& SystemInfo.graphicsShaderLevel >= 45;

			if (canCompute)
			{
				if (s_cullingShader == null)
				{
					s_cullingShader = Resources.Load<ComputeShader>(CullingComputeResource);
				}
				if (s_indirectShader == null)
				{
					s_indirectShader = Shader.Find("Bpsim/LevelProp_Indirect") ?? Resources.Load<Shader>(IndirectShaderResource);
				}
			}

			if (canCompute && s_cullingShader != null && s_indirectShader != null && IsSimpleUnlitCompatible(sourceMaterial))
			{
				m_material = new Material(s_indirectShader)
				{
					name = sourceMaterial.name + "_Indirect",
					renderQueue = sourceMaterial.renderQueue,
					enableInstancing = true,
					hideFlags = HideFlags.DontSave
				};
				if (sourceMaterial.HasProperty("_MainTex"))
				{
					m_material.SetTexture("_MainTex", sourceMaterial.GetTexture("_MainTex"));
					m_material.SetTextureScale("_MainTex", sourceMaterial.GetTextureScale("_MainTex"));
					m_material.SetTextureOffset("_MainTex", sourceMaterial.GetTextureOffset("_MainTex"));
				}
				if (sourceMaterial.HasProperty("_Color"))
				{
					m_material.SetColor("_Color", sourceMaterial.GetColor("_Color"));
				}
				m_material.EnableKeyword("BPSIM_INDIRECT_BUFFER");
				m_ownsMaterial = true;

				int count = m_cpuInstances.Length;
				m_allBuffer = new ComputeBuffer(count, InstanceStride, ComputeBufferType.Structured);
				m_allBuffer.SetData(m_cpuInstances);
				m_visibleBuffer = new ComputeBuffer(count, InstanceStride, ComputeBufferType.Append);
				m_argsBuffer = new ComputeBuffer(1, sizeof(uint) * 5, ComputeBufferType.IndirectArguments);
				m_args[0] = mesh.GetIndexCount(0);
				m_args[1] = 0u;
				m_args[2] = mesh.GetIndexStart(0);
				m_args[3] = mesh.GetBaseVertex(0);
				m_args[4] = 0u;
				m_argsBuffer.SetData(m_args);

				m_kernelId = s_cullingShader.FindKernel("CSMain");
				m_material.SetBuffer("_VisibleInstances", m_visibleBuffer);
				m_useGpuIndirect = m_kernelId >= 0;
			}

			if (!m_useGpuIndirect)
			{
				m_material = sourceMaterial;
				m_material.enableInstancing = true;
				m_ownsMaterial = false;
				m_fallbackMatrices = new Matrix4x4[Mathf.Min(1023, m_cpuInstances.Length)];
				m_fallbackColors = new Vector4[Mathf.Min(1023, m_cpuInstances.Length)];
				m_fallbackBlock = new MaterialPropertyBlock();
			}
		}

		private static bool IsSimpleUnlitCompatible(Material material)
		{
			if (material == null || material.shader == null) return false;
			string name = material.shader.name;
			return name == "Bpsim/Unlit_Texture"
				|| name == "Sprites/Default"
				|| name == "Unlit/Texture"
				|| name == "Unlit/Transparent"
				|| name == "Universal Render Pipeline/Unlit"
				|| name == "Universal Render Pipeline/2D/Sprite-Unlit-Default";
		}

		private void ComputeAggregateBounds()
		{
			Vector4 first = m_cpuInstances[0].BoundsSphere;
			Bounds b = new Bounds(new Vector3(first.x, first.y, first.z), Vector3.one * (first.w * 2f));
			for (int i = 1; i < m_cpuInstances.Length; i++)
			{
				Vector4 s = m_cpuInstances[i].BoundsSphere;
				b.Encapsulate(new Bounds(new Vector3(s.x, s.y, s.z), Vector3.one * (s.w * 2f)));
			}
			m_worldBounds = b;
		}

		private void LateUpdate()
		{
			if (m_mesh == null || m_material == null || m_cpuInstances == null || m_cpuInstances.Length == 0)
			{
				return;
			}

			Camera cam = SceneCamera.Instance != null && SceneCamera.Instance.Camera != null
				? SceneCamera.Instance.Camera
				: Camera.main;

			if (m_useGpuIndirect && cam != null)
			{
				GeometryUtility.CalculateFrustumPlanes(cam, m_frustumPlanes);
				for (int i = 0; i < 6; i++)
				{
					Vector3 n = m_frustumPlanes[i].normal;
					m_frustumVectors[i] = new Vector4(n.x, n.y, n.z, m_frustumPlanes[i].distance);
				}

				m_visibleBuffer.SetCounterValue(0u);
				s_cullingShader.SetBuffer(m_kernelId, "_AllInstances", m_allBuffer);
				s_cullingShader.SetBuffer(m_kernelId, "_VisibleInstances", m_visibleBuffer);
				s_cullingShader.SetVectorArray("_FrustumPlanes", m_frustumVectors);
				s_cullingShader.SetInt("_InstanceCount", m_cpuInstances.Length);
				s_cullingShader.SetFloat("_MaxDrawDistanceSq", m_maxDrawDistanceSq);
				s_cullingShader.SetVector("_CameraPosition", cam.transform.position);

				int groups = (m_cpuInstances.Length + 63) / 64;
				s_cullingShader.Dispatch(m_kernelId, groups, 1, 1);
				ComputeBuffer.CopyCount(m_visibleBuffer, m_argsBuffer, sizeof(uint));

				Graphics.DrawMeshInstancedIndirect(
					m_mesh,
					0,
					m_material,
					m_worldBounds,
					m_argsBuffer,
					0,
					null,
					UnityEngine.Rendering.ShadowCastingMode.Off,
					false,
					m_layer);
				return;
			}

			// Fallback path: CPU frustum cull + DrawMeshInstanced batches of up to 1023.
			bool hasFrustum = cam != null;
			if (hasFrustum)
			{
				GeometryUtility.CalculateFrustumPlanes(cam, m_frustumPlanes);
			}
			int batchCount = 0;
			for (int i = 0; i < m_cpuInstances.Length; i++)
			{
				InstanceRecord rec = m_cpuInstances[i];
				if (hasFrustum && !IsSphereInFrustum(rec.BoundsSphere))
				{
					continue;
				}
				m_fallbackMatrices[batchCount] = rec.ObjectToWorld;
				m_fallbackColors[batchCount] = rec.Color;
				batchCount++;
				if (batchCount == m_fallbackMatrices.Length)
				{
					FlushFallbackBatch(batchCount);
					batchCount = 0;
				}
			}
			if (batchCount > 0)
			{
				FlushFallbackBatch(batchCount);
			}
		}

		private bool IsSphereInFrustum(Vector4 sphere)
		{
			Vector3 center = new Vector3(sphere.x, sphere.y, sphere.z);
			float radius = sphere.w;
			for (int i = 0; i < 6; i++)
			{
				if (m_frustumPlanes[i].GetDistanceToPoint(center) < -radius)
				{
					return false;
				}
			}
			return true;
		}

		private void FlushFallbackBatch(int count)
		{
			m_fallbackBlock.Clear();
			m_fallbackBlock.SetVectorArray("_Color", m_fallbackColors);
			Graphics.DrawMeshInstanced(
				m_mesh,
				0,
				m_material,
				m_fallbackMatrices,
				count,
				m_fallbackBlock,
				UnityEngine.Rendering.ShadowCastingMode.Off,
				false,
				m_layer);
		}

		private void ReleaseBuffers()
		{
			m_allBuffer?.Release();
			m_allBuffer = null;
			m_visibleBuffer?.Release();
			m_visibleBuffer = null;
			m_argsBuffer?.Release();
			m_argsBuffer = null;
			if (m_ownsMaterial && m_material != null)
			{
				if (Application.isPlaying) Destroy(m_material);
				else DestroyImmediate(m_material);
				m_material = null;
				m_ownsMaterial = false;
			}
			m_useGpuIndirect = false;
		}

		private void OnDestroy()
		{
			ReleaseBuffers();
		}
	}
}
