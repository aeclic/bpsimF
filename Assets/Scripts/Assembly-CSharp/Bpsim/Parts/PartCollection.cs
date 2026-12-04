using System;
using System.Collections.Generic;

namespace Bpsim.Parts
{
	public class PartCollection<T>
	{
		public class Entry
		{
			private SortedList<int, T> m_data;

			public IReadOnlyDictionary<int, T> Data => m_data;

			public Entry()
			{
				m_data = new SortedList<int, T>();
			}

			public void Add(int index, T value)
			{
				m_data.Add(index, value);
			}

			public void Remove(int index)
			{
				m_data.Remove(index);
			}

			public T Get(int index)
			{
				return m_data[index];
			}

			public bool TryGet(int index, out T result)
			{
				return m_data.TryGetValue(index, out result);
			}
		}

		private Entry[] m_data;

		private Dictionary<int, Entry> m_customData;

		public int Length => (int)PartType.Max;

		/// <summary>枚举集合中所有已包含部件的类型（原版 0..Max-1 与 Mod 自定义顶级类型）。</summary>
		public IEnumerable<PartType> PartTypes
		{
			get
			{
				for (int i = 0; i < m_data.Length; i++)
				{
					if (m_data[i] != null && m_data[i].Data.Count > 0)
					{
						yield return (PartType)i;
					}
				}
				if (m_customData != null)
				{
					foreach (KeyValuePair<int, Entry> kv in m_customData)
					{
						if (kv.Value != null && kv.Value.Data.Count > 0)
						{
							yield return (PartType)kv.Key;
						}
					}
				}
			}
		}

		public PartCollection()
		{
			// 必须按 PartType.Max 分配：旧的硬编码 49 在加入 FuelBox/FuelTube
			// （Max 改成 51）之后会让索引 49/50 在边界检查通过的情况下仍然越界，
			// 表现为进 Play 就 IndexOutOfRangeException、整个模拟起不来。
			m_data = new Entry[(int)PartType.Max];
		}

		public void AddPart(PartTypeInfo typeInfo, T value)
		{
			int partType = (int)typeInfo.PartType;
			if (partType < 0)
			{
				throw new ArgumentOutOfRangeException("PartType");
			}
			if (partType < m_data.Length)
			{
				if (m_data[partType] == null)
				{
					m_data[partType] = new Entry();
				}
				m_data[partType].Add(typeInfo.PartIndex, value);
				return;
			}
			m_customData ??= new Dictionary<int, Entry>();
			if (!m_customData.TryGetValue(partType, out Entry customEntry))
			{
				customEntry = new Entry();
				m_customData.Add(partType, customEntry);
			}
			customEntry.Add(typeInfo.PartIndex, value);
		}

		public void RemovePart(PartTypeInfo typeInfo)
		{
			int partType = (int)typeInfo.PartType;
			if (partType < 0)
			{
				throw new ArgumentOutOfRangeException("PartType");
			}
			if (partType < m_data.Length)
			{
				m_data[partType]?.Remove(typeInfo.PartIndex);
				return;
			}
			if (m_customData != null && m_customData.TryGetValue(partType, out Entry customEntry))
			{
				customEntry.Remove(typeInfo.PartIndex);
				if (customEntry.Data.Count == 0)
				{
					m_customData.Remove(partType);
				}
			}
		}

		public Entry FindParts(PartType partType)
		{
			int id = (int)partType;
			if (id < 0)
			{
				throw new ArgumentOutOfRangeException("partType");
			}
			if (id < m_data.Length)
			{
				return m_data[id];
			}
			if (m_customData != null && m_customData.TryGetValue(id, out Entry customEntry))
			{
				return customEntry;
			}
			return null;
		}

		public bool TryFindParts(PartType partType, out Entry entry)
		{
			int id = (int)partType;
			if (id < 0)
			{
				entry = null;
				return false;
			}
			if (id < m_data.Length)
			{
				if (m_data[id] == null)
				{
					entry = null;
					return false;
				}
				entry = m_data[id];
				return true;
			}
			if (m_customData != null && m_customData.TryGetValue(id, out entry) && entry != null && entry.Data.Count > 0)
			{
				return true;
			}
			entry = null;
			return false;
		}

		public T FindPart(PartTypeInfo typeInfo)
		{
			return FindParts(typeInfo.PartType).Get(typeInfo.PartIndex);
		}

		public bool TryFindPart(PartTypeInfo typeInfo, out T result)
		{
			if (!TryFindParts(typeInfo.PartType, out var entry))
			{
				result = default(T);
				return false;
			}
			return entry.TryGet(typeInfo.PartIndex, out result);
		}
	}
}
