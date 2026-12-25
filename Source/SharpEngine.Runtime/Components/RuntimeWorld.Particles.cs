using SharpEngine.Particles;

namespace SharpEngine.Components;

public sealed partial class RuntimeWorld
{
    public ParticleSnapshot Particles
    {
        get
        {
            CheckThread();
            return ParticleDomain.BuildSnapshot();
        }
    }
}
