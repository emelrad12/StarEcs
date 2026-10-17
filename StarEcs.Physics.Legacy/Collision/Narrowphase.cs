using System.Numerics;

namespace StarEcs.Physics.Legacy;

internal static class Narrowphase
{
    /// <summary>The margin plus the pair's relative linear displacement over the step, so straight-line approaches cannot skip a contact.</summary>
    internal static float PairSpeculativeDistance(float margin, Vector2 velocityA, Vector2 velocityB, float deltaTime) =>
        margin + (velocityB - velocityA).Length() * deltaTime;

    internal static Manifold Collide(Shape2D shapeA, int partA, Pose poseA, Shape2D shapeB, int partB, Pose poseB, float speculativeDistance, float linearSlop)
    {
        if (shapeA.Kind == ShapeKind.Circle)
        {
            if (shapeB.Kind == ShapeKind.Circle)
            {
                return ManifoldBuilder.CollideCircles(shapeA.Center, shapeA.Radius, poseA, shapeB.Center, shapeB.Radius, poseB, speculativeDistance);
            }

            // Collide with the polygon first, then express the result from the circle's side.
            Manifold swapped = ManifoldBuilder.CollidePolygonAndCircle(shapeB.Parts[partB], poseB, shapeA.Center, shapeA.Radius, poseA, speculativeDistance);
            swapped.Normal = -swapped.Normal;
            for (var index = 0; index < swapped.PointCount; index++)
            {
                swapped.Points[index].AnchorA += poseB.Position - poseA.Position;
            }

            return swapped;
        }

        return shapeB.Kind == ShapeKind.Circle
            ? ManifoldBuilder.CollidePolygonAndCircle(shapeA.Parts[partA], poseA, shapeB.Center, shapeB.Radius, poseB, speculativeDistance)
            : ManifoldBuilder.CollidePolygons(shapeA.Parts[partA], poseA, shapeB.Parts[partB], poseB, speculativeDistance, linearSlop);
    }
}
