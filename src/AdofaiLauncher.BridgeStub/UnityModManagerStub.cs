using System;

namespace UnityModManagerNet
{
    public partial class UnityModManager
    {
        public class ModEntry
        {
            public readonly ModLogger Logger = new ModLogger();
            public bool Enabled;
            public Func<ModEntry, bool, bool> OnToggle;
            public Action<ModEntry, float> OnUpdate;

            public class ModLogger
            {
                public void Log(string str) { }
                public void Error(string str) { }
                public void Warning(string str) { }
            }
        }
    }
}
