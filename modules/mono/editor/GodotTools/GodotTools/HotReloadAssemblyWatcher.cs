using Godot;
using GodotTools.Build;
using GodotTools.Internals;
using JetBrains.Annotations;

namespace GodotTools
{
    public partial class HotReloadAssemblyWatcher : Node
    {
#nullable disable
        private Timer _watchTimer;
#nullable enable

        public override void _Notification(int what)
        {
            if (what == Node.NotificationWMWindowFocusIn)
            {
                RestartTimer();
                TryReloadAssemblies();
            }
        }

        private void TimerTimeout()
        {
            TryReloadAssemblies();
        }

        // Reloading while a build is running can load a partially written assembly,
        // so defer until the build finishes. The timer keeps polling, so the reload
        // happens on a later tick once the build is done.
        private static void TryReloadAssemblies()
        {
            if (BuildManager.IsBuildInProgress)
                return;

            if (Internal.IsAssembliesReloadingNeeded())
            {
                BuildManager.UpdateLastValidBuildDateTime();
                Internal.ReloadAssemblies();
            }
        }

        [UsedImplicitly]
        public void RestartTimer()
        {
            // May be called (e.g. on window focus) before _Ready creates the timer.
            if (_watchTimer == null)
                return;

            _watchTimer.Stop();
            _watchTimer.Start();
        }

        public override void _Ready()
        {
            base._Ready();

            _watchTimer = new Timer
            {
                OneShot = false,
                WaitTime = 0.5f
            };
            _watchTimer.Timeout += TimerTimeout;
            AddChild(_watchTimer);
            _watchTimer.Start();
        }
    }
}
