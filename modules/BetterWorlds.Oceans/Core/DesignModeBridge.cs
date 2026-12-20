using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace BetterWorlds.Oceans.Core
{
    /// <summary>
    /// Talks to the Director's DesignMode (contract A2.1) by reflection, so this module builds and works with a Director that does not have it
    /// yet (every call is then a no-op / "not in design mode"). Members used: <c>Active</c>, <c>CanEdit</c>, <c>NotifyWorldgenChanged(string, IReadOnlyList&lt;string&gt;, Rect?)</c>.
    /// </summary>
    public static class DesignModeBridge
    {
        private static Type? _type;
        private static bool _looked;

        private static Type? Type
        {
            get
            {
                if (!_looked)
                {
                    _looked = true;
                    try { _type = System.Type.GetType("BetterWorlds.Director.Core.DesignMode, BetterWorlds.Director"); } catch { _type = null; }
                }
                return _type;
            }
        }

        private static bool ReadBool(string name)
        {
            try { return Type?.GetProperty(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is bool b && b; }
            catch { return false; }
        }

        /// <summary>Design mode is on for the loaded world.</summary>
        public static bool Active => ReadBool("Active");

        /// <summary>Design mode is on AND this player may edit (host / single player / admin).</summary>
        public static bool CanEdit => ReadBool("CanEdit");

        /// <summary>Reports a worldgen input change (file already written, snapshot already republished). No-op without DesignMode.</summary>
        public static bool NotifyWorldgenChanged(string module, IReadOnlyList<string> files, Rect? area)
        {
            try
            {
                MethodInfo? m = Type?.GetMethod("NotifyWorldgenChanged", BindingFlags.Public | BindingFlags.Static);
                if (m == null) return false;
                m.Invoke(null, new object?[] { module, files, area });
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[BetterOceans] DesignMode.NotifyWorldgenChanged failed: {(ex.InnerException ?? ex).Message}");
                return false;
            }
        }
    }
}
