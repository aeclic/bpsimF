using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;

namespace Bpsim.ComponentModel
{
	public class DependencyProxy<TSource> : DependencyObject where TSource : ObservableObject
	{
		private TSource m_source;

		private Dictionary<string, DependencyProperty> m_properties;

		private Dictionary<string, PropertyChangedEventHandler> m_sourceHandlers;

		public TSource Source => m_source;

		public IReadOnlyDictionary<string, DependencyProperty> Properties => m_properties;

		public DependencyProxy(TSource source)
		{
			PropertyInfo[] properties = typeof(TSource).GetProperties(BindingFlags.Public | BindingFlags.Instance);
			m_source = source;
			m_properties = new Dictionary<string, DependencyProperty>(properties.Length);
			m_sourceHandlers = new Dictionary<string, PropertyChangedEventHandler>(properties.Length);
			PropertyInfo[] array = properties;
			foreach (PropertyInfo property in array)
			{
				if (property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0)
				{
					Register(property);
				}
			}
		}

		public DependencyProperty GetProperty(string name)
		{
			return m_properties[name];
		}

		public DependencyProperty<T> GetProperty<T>(string name)
		{
			return (DependencyProperty<T>)m_properties[name];
		}

		public void Register(string name)
		{
			Register(typeof(TSource).GetProperty(name));
		}

		public void Unregister(string name)
		{
			if (m_source != null && m_sourceHandlers.TryGetValue(name, out PropertyChangedEventHandler handler))
			{
				m_source.PropertyChanged -= handler;
				m_sourceHandlers.Remove(name);
			}
			if (m_properties.TryGetValue(name, out DependencyProperty property))
			{
				property.Unbind();
				m_properties.Remove(name);
			}
		}

		public void Unregister()
		{
			if (m_source != null)
			{
				foreach (PropertyChangedEventHandler handler in m_sourceHandlers.Values)
				{
					m_source.PropertyChanged -= handler;
				}
			}
			m_sourceHandlers.Clear();
			foreach (DependencyProperty value in m_properties.Values)
			{
				value.Unbind();
			}
		}

		private void Register(PropertyInfo property)
		{
			GetType().GetMethod("RegisterGeneric", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).MakeGenericMethod(property.PropertyType).Invoke(this, new object[1] { property });
		}

		private void RegisterGeneric<TProperty>(PropertyInfo property)
		{
			Func<TProperty> getter = (Func<TProperty>)Delegate.CreateDelegate(typeof(Func<TProperty>), m_source, property.GetGetMethod());
			Action<TProperty> setter = (Action<TProperty>)Delegate.CreateDelegate(typeof(Action<TProperty>), m_source, property.GetSetMethod());
			DependencyProperty<TProperty> dependencyProperty = new DependencyProperty<TProperty>();
			string propertyName = property.Name;
			dependencyProperty.Value = getter();
			PropertyChangedEventHandler handler = delegate(object sender, PropertyChangedEventArgs args)
			{
				if (args.PropertyName == propertyName)
				{
					dependencyProperty.Value = getter();
				}
			};
			m_source.PropertyChanged += handler;
			m_sourceHandlers[propertyName] = handler;
			dependencyProperty.Bind(delegate
			{
				setter(dependencyProperty.Value);
				dependencyProperty.Value = getter();
			});
			m_properties.Add(propertyName, dependencyProperty);
		}
	}
}
