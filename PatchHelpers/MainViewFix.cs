using UnityEngine;

namespace UnityScaleFix
{
    internal static class MainViewFix
    {
        public static void AfterSetPosition(object self)
        {
            Debug.Log("[UnityScaleFix] MainView.SetPosition postfix hit");
        }
    }
}