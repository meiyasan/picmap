using RootView.Physics;

namespace RootView.Rendering
{
    /// <summary>
    /// The particle of the event shown that is picked out: its track is drawn heavier and its hits
    /// larger, and everything else fainter. One for everything that draws; it is let go when
    /// another event is shown.
    /// </summary>
    public static class EventSelection
    {
        private static int particle = -1;
        private static bool listening;

        /// <summary>Index of the picked particle in the event shown; -1 for none.</summary>
        public static int Particle
        {
            get => particle;
            set
            {
                if (!listening)
                {
                    listening = true;
                    EventQueue.Published += _ => particle = -1;
                }
                if (particle == value) return;
                particle = value;
                EventQueue.NotifyStyleChanged();
            }
        }
    }
}
