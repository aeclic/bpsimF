using UnityEngine;

internal static class _0024BurstDirectCallInitializer
{
	[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
	private static void Initialize()
	{
		// Legacy decompiled Burst direct-call pre-registration for FanPropellerSystem
		// is no longer needed because FanPropellerSystem now uses standard [BurstCompile]
		// IJobChunk / IJobParallelFor jobs registered automatically by Burst AOT.
	}
}
