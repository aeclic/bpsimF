using System;
using System.Collections.Generic;
using Bpsim.Modding;

namespace Bpsim.Mods
{
	/// <summary>单条前置 Mod 依赖的求值状态。</summary>
	public enum ModDependencyState
	{
		Satisfied = 0,
		Missing = 1,
		VersionTooLow = 2,
		Disabled = 3,
		NotLoaded = 4,
		OptionalMissing = 5
	}

	/// <summary>单条前置 Mod 依赖的求值结果。</summary>
	public sealed class ModDependencyReport
	{
		public ModDependencySpec Spec;
		public ModPackage Resolved;
		public ModDependencyState State;
		public string Message;

		public bool IsBlocking => State == ModDependencyState.Missing
			|| State == ModDependencyState.VersionTooLow
			|| State == ModDependencyState.Disabled
			|| State == ModDependencyState.NotLoaded;

		public string DisplayTarget => Resolved != null ? Resolved.DisplayName : (Spec != null ? Spec.DisplayName : "?");
	}

	/// <summary>
	/// 前置 Mod 依赖解析器：匹配、版本校验、拓扑加载排序、传递前置与反向依赖收集。
	/// 全部为纯数据操作，无 UnityEngine 运行时副作用，便于无头自测。
	/// </summary>
	public static class ModDependencyResolver
	{
		public static bool Matches(ModDependencySpec dep, ModPackage pkg)
		{
			if (dep == null || pkg == null || pkg.Manifest == null)
			{
				return false;
			}
			if (dep.guid != Guid.Empty && pkg.Guid == dep.guid)
			{
				return true;
			}
			if (!string.IsNullOrWhiteSpace(dep.id))
			{
				string target = dep.id.Trim();
				if (string.Equals(pkg.Id, target, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
				if (string.Equals(ModXml.SanitizeId(target), pkg.Id, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
			return false;
		}

		public static ModPackage FindMatch(ModDependencySpec dep, IReadOnlyList<ModPackage> packages)
		{
			if (dep == null || packages == null)
			{
				return null;
			}
			// 优先按 GUID 精确匹配，避免不同目录名导致歧义
			if (dep.guid != Guid.Empty)
			{
				for (int i = 0; i < packages.Count; i++)
				{
					ModPackage p = packages[i];
					if (p != null && p.Guid == dep.guid)
					{
						return p;
					}
				}
			}
			for (int i = 0; i < packages.Count; i++)
			{
				ModPackage p = packages[i];
				if (Matches(dep, p))
				{
					return p;
				}
			}
			return null;
		}

		public static List<ModDependencyReport> Evaluate(ModPackage pkg, IReadOnlyList<ModPackage> packages, bool requireLoaded = true)
		{
			List<ModDependencyReport> reports = new List<ModDependencyReport>();
			List<ModDependencySpec> deps = pkg?.Manifest?.dependencies;
			if (deps == null || deps.Count == 0)
			{
				return reports;
			}

			for (int i = 0; i < deps.Count; i++)
			{
				ModDependencySpec dep = deps[i];
				if (dep == null) continue;
				ModPackage target = FindMatch(dep, packages);
				if (target == null)
				{
					bool opt = dep.optional;
					reports.Add(new ModDependencyReport
					{
						Spec = dep,
						Resolved = null,
						State = opt ? ModDependencyState.OptionalMissing : ModDependencyState.Missing,
						Message = opt
							? "可选前置未安装：" + dep.DisplayName
							: "缺少前置 Mod：" + dep.DisplayName + (string.IsNullOrEmpty(dep.minVersion) ? "" : " (≥ v" + dep.minVersion + ")")
					});
					continue;
				}

				if (!string.IsNullOrWhiteSpace(dep.minVersion) && ModManager.CompareVersion(target.Version, dep.minVersion) < 0)
				{
					reports.Add(new ModDependencyReport
					{
						Spec = dep,
						Resolved = target,
						State = dep.optional ? ModDependencyState.OptionalMissing : ModDependencyState.VersionTooLow,
						Message = "前置 Mod 版本过低：" + target.DisplayName + "（需要 ≥ v" + dep.minVersion + "，当前 v" + target.Version + "）"
					});
					continue;
				}

				if (!target.Enabled)
				{
					reports.Add(new ModDependencyReport
					{
						Spec = dep,
						Resolved = target,
						State = dep.optional ? ModDependencyState.OptionalMissing : ModDependencyState.Disabled,
						Message = "前置 Mod 未启用：" + target.DisplayName
					});
					continue;
				}

				if (requireLoaded && !target.IsLoaded)
				{
					reports.Add(new ModDependencyReport
					{
						Spec = dep,
						Resolved = target,
						State = dep.optional ? ModDependencyState.OptionalMissing : ModDependencyState.NotLoaded,
						Message = "前置 Mod 未能加载：" + target.DisplayName + (string.IsNullOrEmpty(target.Error) ? "" : "（" + target.Error + "）")
					});
					continue;
				}

				reports.Add(new ModDependencyReport
				{
					Spec = dep,
					Resolved = target,
					State = ModDependencyState.Satisfied,
					Message = "已就绪：" + target.DisplayName + " v" + target.Version
				});
			}

			return reports;
		}

		public static bool HasBlockingIssues(List<ModDependencyReport> reports, out string summary)
		{
			summary = null;
			if (reports == null || reports.Count == 0)
			{
				return false;
			}
			List<string> issues = new List<string>();
			for (int i = 0; i < reports.Count; i++)
			{
				if (reports[i] != null && reports[i].IsBlocking)
				{
					issues.Add(reports[i].Message);
				}
			}
			if (issues.Count == 0)
			{
				return false;
			}
			summary = string.Join("；", issues.ToArray());
			return true;
		}

		/// <summary>
		/// 按依赖关系做稳定拓扑排序（前置 Mod 在前，依赖者在后）。
		/// 存在循环依赖时不会死循环，剩余节点按原顺序追加在尾部。
		/// </summary>
		public static List<ModPackage> SortByLoadOrder(IReadOnlyList<ModPackage> packages)
		{
			List<ModPackage> ordered = new List<ModPackage>();
			if (packages == null || packages.Count == 0)
			{
				return ordered;
			}

			int n = packages.Count;
			Dictionary<ModPackage, int> indexOf = new Dictionary<ModPackage, int>(n);
			for (int i = 0; i < n; i++)
			{
				if (packages[i] != null && !indexOf.ContainsKey(packages[i]))
				{
					indexOf[packages[i]] = i;
				}
			}

			int[] indegree = new int[n];
			List<int>[] adj = new List<int>[n];
			for (int i = 0; i < n; i++)
			{
				adj[i] = new List<int>();
			}

			for (int i = 0; i < n; i++)
			{
				ModPackage pkg = packages[i];
				List<ModDependencySpec> deps = pkg?.Manifest?.dependencies;
				if (deps == null) continue;
				HashSet<int> addedEdges = new HashSet<int>();
				for (int d = 0; d < deps.Count; d++)
				{
					ModPackage prereq = FindMatch(deps[d], packages);
					if (prereq == null || prereq == pkg) continue;
					if (indexOf.TryGetValue(prereq, out int pIdx) && addedEdges.Add(pIdx))
					{
						adj[pIdx].Add(i);
						indegree[i]++;
					}
				}
			}

			bool[] emitted = new bool[n];
			// 每次挑原始顺序里最靠前、入度为 0 的节点，保证确定性顺序
			while (ordered.Count < n)
			{
				int next = -1;
				for (int i = 0; i < n; i++)
				{
					if (!emitted[i] && indegree[i] == 0)
					{
						next = i;
						break;
					}
				}
				if (next < 0)
				{
					// 存在循环依赖：按原顺序把剩余包补上
					for (int i = 0; i < n; i++)
					{
						if (!emitted[i] && packages[i] != null)
						{
							emitted[i] = true;
							ordered.Add(packages[i]);
						}
					}
					break;
				}
				emitted[next] = true;
				if (packages[next] != null)
				{
					ordered.Add(packages[next]);
				}
				List<int> edges = adj[next];
				for (int e = 0; e < edges.Count; e++)
				{
					indegree[edges[e]]--;
				}
			}

			return ordered;
		}

		/// <summary>
		/// 收集启用 <paramref name="target"/> 所需的全部传递硬前置（按从底层到顶层的加载顺序，不含 target 本身）。
		/// 若存在缺失或版本过低的硬前置，返回 false 并在 <paramref name="blockingError"/> 给出可读原因。
		/// </summary>
		public static bool CollectRequiredPrerequisites(
			ModPackage target,
			IReadOnlyList<ModPackage> packages,
			out List<ModPackage> orderedPrereqs,
			out string blockingError)
		{
			orderedPrereqs = new List<ModPackage>();
			blockingError = null;
			if (target == null || target.Manifest == null || !target.Manifest.HasDependencies)
			{
				return true;
			}

			HashSet<ModPackage> visiting = new HashSet<ModPackage>();
			HashSet<ModPackage> visited = new HashSet<ModPackage>();
			List<string> problems = new List<string>();
			VisitPrerequisites(target, packages, visiting, visited, orderedPrereqs, problems);
			if (problems.Count > 0)
			{
				blockingError = string.Join("；", problems.ToArray());
				return false;
			}
			return true;
		}

		private static void VisitPrerequisites(
			ModPackage current,
			IReadOnlyList<ModPackage> packages,
			HashSet<ModPackage> visiting,
			HashSet<ModPackage> visited,
			List<ModPackage> result,
			List<string> problems)
		{
			if (current == null || !visiting.Add(current))
			{
				return;
			}
			List<ModDependencySpec> deps = current.Manifest?.dependencies;
			if (deps != null)
			{
				for (int i = 0; i < deps.Count; i++)
				{
					ModDependencySpec dep = deps[i];
					if (dep == null || dep.optional) continue;
					ModPackage match = FindMatch(dep, packages);
					if (match == null)
					{
						problems.Add("缺少前置 Mod：" + dep.DisplayName
							+ (string.IsNullOrEmpty(dep.minVersion) ? "" : " (≥ v" + dep.minVersion + ")"));
						continue;
					}
					if (!string.IsNullOrWhiteSpace(dep.minVersion) && ModManager.CompareVersion(match.Version, dep.minVersion) < 0)
					{
						problems.Add("前置 Mod 版本过低：" + match.DisplayName + "（需要 ≥ v" + dep.minVersion + "，当前 v" + match.Version + "）");
						continue;
					}
					if (match == current) continue;
					if (!visited.Contains(match))
					{
						VisitPrerequisites(match, packages, visiting, visited, result, problems);
						if (visited.Add(match))
						{
							result.Add(match);
						}
					}
				}
			}
			visiting.Remove(current);
		}

		/// <summary>
		/// 收集直接或间接硬依赖 <paramref name="target"/> 的所有 Mod（按「最外层依赖者优先」顺序，便于级联卸载）。
		/// </summary>
		public static List<ModPackage> CollectHardDependents(ModPackage target, IReadOnlyList<ModPackage> packages)
		{
			List<ModPackage> result = new List<ModPackage>();
			if (target == null || packages == null)
			{
				return result;
			}
			HashSet<ModPackage> seen = new HashSet<ModPackage> { target };
			Queue<ModPackage> queue = new Queue<ModPackage>();
			queue.Enqueue(target);
			while (queue.Count > 0)
			{
				ModPackage cur = queue.Dequeue();
				for (int i = 0; i < packages.Count; i++)
				{
					ModPackage candidate = packages[i];
					if (candidate == null || seen.Contains(candidate)) continue;
					List<ModDependencySpec> deps = candidate.Manifest?.dependencies;
					if (deps == null) continue;
					for (int d = 0; d < deps.Count; d++)
					{
						if (deps[d] != null && !deps[d].optional && Matches(deps[d], cur))
						{
							seen.Add(candidate);
							result.Add(candidate);
							queue.Enqueue(candidate);
							break;
						}
					}
				}
			}
			// 反转：先卸载最外层依赖者，再卸载中间层
			result.Reverse();
			return result;
		}
	}
}
