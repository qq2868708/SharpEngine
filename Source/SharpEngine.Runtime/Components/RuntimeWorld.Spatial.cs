using SharpEngine.Spatial;

namespace SharpEngine.Components;

public sealed partial class RuntimeWorld
{
    public CollisionSnapshot Collision
    {
        get
        {
            CheckThread();
            return NavigationDomain.BuildCollisionSnapshot();
        }
    }

    public NavigationSnapshot Navigation
    {
        get
        {
            CheckThread();
            return NavigationDomain.BuildNavigationSnapshot();
        }
    }

    internal void SyncDrivenNavigationPositions()
    {
        NavigationDomain.SyncDrivenNavigationPositions();
    }
}
