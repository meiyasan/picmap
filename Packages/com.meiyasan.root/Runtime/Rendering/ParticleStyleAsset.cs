using UnityEngine;

namespace RootView.Rendering
{
    /// <summary>
    /// A particle style table kept as an asset of the project: shared through the project like any
    /// other asset, chosen in the Detectors window's Style tab, and edited there or in the Inspector.
    /// Using it copies it into the table in use; saving writes the table in use back into it.
    /// </summary>
    [CreateAssetMenu(menuName = "ROOT/Particle style", fileName = "Particle style")]
    public sealed class ParticleStyleAsset : ScriptableObject
    {
        public ParticleStyleTable Table = ParticleStyleTable.ByCharge();
    }
}
