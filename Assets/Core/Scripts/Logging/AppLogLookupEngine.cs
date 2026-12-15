using System;
using System.Collections.Generic;
using UnityEngine;

namespace Core.Logging
{
    /// <summary>
    /// AppLogManager のログエントリーに対する高速ルックアップ（ターゲット別・タグ別・名前別）および有効判定を担当するクラス。
    /// </summary>
    public class AppLogLookupEngine
    {
        private readonly struct TargetTagKey : IEquatable<TargetTagKey>
        {
#if UNITY_6000_5_OR_NEWER
            public readonly EntityId TargetId;
#else
            public readonly int TargetId;
#endif
            public readonly string Tag;

#if UNITY_6000_5_OR_NEWER
            public TargetTagKey(EntityId targetId, string tag)
#else
            public TargetTagKey(int targetId, string tag)
#endif
            {
                TargetId = targetId;
                Tag = tag ?? string.Empty;
            }

            public bool Equals(TargetTagKey other)
            {
                return TargetId.Equals(other.TargetId) &&
                       StringComparer.OrdinalIgnoreCase.Equals(Tag, other.Tag);
            }

            public override bool Equals(object obj)
            {
                return obj is TargetTagKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = TargetId.GetHashCode();
                    return (hash * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(Tag);
                }
            }
        }

        private readonly object _lock = new object();
        private readonly Dictionary<UnityEngine.Object, LogInstanceEntry> _objectLookup = new Dictionary<UnityEngine.Object, LogInstanceEntry>();
        private readonly Dictionary<string, LogInstanceEntry> _nameLookup = new Dictionary<string, LogInstanceEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<TargetTagKey, LogInstanceEntry> _targetTagLookup = new Dictionary<TargetTagKey, LogInstanceEntry>();

        public void BuildLookup(List<LogCategoryGroup> categoryGroups)
        {
            lock (_lock)
            {
                _objectLookup.Clear();
                _nameLookup.Clear();
                _targetTagLookup.Clear();

                if (categoryGroups == null) return;

                foreach (var group in categoryGroups)
                {
                    if (group == null || group.entries == null) continue;

                    foreach (var entry in group.entries)
                    {
                        if (entry == null) continue;

                        if (!ReferenceEquals(entry.target, null))
                        {
                            try
                            {
                                if (!_objectLookup.ContainsKey(entry.target))
                                {
                                    _objectLookup[entry.target] = entry;
                                }

                                AppLogger.RegisterContext(entry.target);

                                if (!string.IsNullOrEmpty(entry.tag) && TryCreateTargetTagKey(entry.target, entry.tag, out var key))
                                {
                                    _targetTagLookup[key] = entry;
                                }
                            }
                            catch (Exception) { }
                        }

                        if (!string.IsNullOrEmpty(entry.tag))
                        {
                            _nameLookup[entry.tag] = entry;
                        }

                        if (!string.IsNullOrEmpty(entry.label))
                        {
                            _nameLookup[entry.label] = entry;
                        }
                    }
                }
            }
        }

        public bool IsLogEnabled(UnityEngine.Object targetObject, AppLogLevel level, string subTag)
        {
            lock (_lock)
            {
                try
                {
                    if (!string.IsNullOrEmpty(subTag))
                    {
                        if (!ReferenceEquals(targetObject, null) &&
                            TryCreateTargetTagKey(targetObject, subTag, out var targetTagKey) &&
                            _targetTagLookup.TryGetValue(targetTagKey, out var targetTagEntry))
                        {
                            return targetTagEntry.IsEnabled(level);
                        }

                        if (_nameLookup.TryGetValue(subTag, out var tagEntry))
                        {
                            return tagEntry.IsEnabled(level);
                        }
                    }

                    if (ReferenceEquals(targetObject, null)) return true;

                    if (_objectLookup.TryGetValue(targetObject, out var entry))
                    {
                        return entry.IsEnabled(level);
                    }
                }
                catch (Exception)
                {
                    return true;
                }

                return true; // 未登録コンポーネントはデフォルト表示 (ON)
            }
        }

        public bool IsLogEnabled(string nameTag, AppLogLevel level)
        {
            if (string.IsNullOrEmpty(nameTag)) return true;

            lock (_lock)
            {
                try
                {
                    if (_nameLookup.TryGetValue(nameTag, out var entry))
                    {
                        return entry.IsEnabled(level);
                    }

                    foreach (var kvp in _nameLookup)
                    {
                        if (kvp.Key.IndexOf(nameTag, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return kvp.Value.IsEnabled(level);
                        }
                    }
                }
                catch (Exception)
                {
                    return true;
                }

                return true; // 未登録タグはデフォルト表示 (ON)
            }
        }

        public bool IsTagRegistered(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return false;
            lock (_lock)
            {
                return _nameLookup.ContainsKey(tag);
            }
        }

        private static bool TryCreateTargetTagKey(UnityEngine.Object target, string tag, out TargetTagKey key)
        {
            if (ReferenceEquals(target, null) || string.IsNullOrEmpty(tag))
            {
                key = default;
                return false;
            }

            try
            {
#if UNITY_6000_5_OR_NEWER
                key = new TargetTagKey(target.GetEntityId(), tag);
#else
                key = new TargetTagKey(target.GetInstanceID(), tag);
#endif
                return true;
            }
            catch (Exception)
            {
                key = default;
                return false;
            }
        }

        public static string GetTargetTagKey(UnityEngine.Object target, string tag)
        {
            if (ReferenceEquals(target, null)) return tag;
            try
            {
#if UNITY_6000_5_OR_NEWER
                return $"{target.GetEntityId()}:{tag}";
#else
                return $"{target.GetInstanceID()}:{tag}";
#endif
            }
            catch (Exception)
            {
                return tag;
            }
        }
    }
}
