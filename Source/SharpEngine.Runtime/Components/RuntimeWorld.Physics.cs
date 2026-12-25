using System.Numerics;
using SharpEngine.Physics;

namespace SharpEngine.Components;

public sealed partial class RuntimeWorld
{
    public Vector3 PhysicsGravity
    {
        get
        {
            CheckThread();
            return PhysicsDomain.Gravity;
        }
        set
        {
            CheckThread();
            PhysicsDomain.Gravity = value;
        }
    }

    public PhysicsLayerMatrix PhysicsLayerMatrix
    {
        get
        {
            CheckThread();
            return PhysicsDomain.LayerMatrix;
        }
    }

    public PhysicsSnapshot Physics
    {
        get
        {
            CheckThread();
            return PhysicsDomain.BuildSnapshot();
        }
    }
}
