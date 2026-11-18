namespace RootView.Physics
{
    /// <summary>
    /// Where an event happened: the point its primaries leave from. What a view turns about, and
    /// what "the vertex" means to anything that is not a particle.
    /// </summary>
    public static class InteractionPoint
    {
        /// <summary>
        /// The vertex of the earliest primary of an event, in the detector's frame (cm); of its
        /// earliest particle of any kind if none is marked primary. False for an event without
        /// particles, which has no such point.
        /// </summary>
        public static bool TryFind(Event source, out Vec3 point)
        {
            point = default;
            if (source == null) return false;
            ParticleTable particles = source.Particles;
            int found = -1;
            bool foundPrimary = false;
            for (int i = 0; i < particles.Count; i++)
            {
                bool primary = particles.Status[i] == ParticleStatus.Primary;
                if (foundPrimary && !primary) continue;
                if (found < 0 || (primary && !foundPrimary) || particles.Time[i] < particles.Time[found])
                {
                    found = i;
                    foundPrimary = primary;
                }
            }
            if (found < 0) return false;
            point = particles.Vertex[found];
            return true;
        }
    }
}
