#if MESHLAB_BURST && MESHLAB_COLLECTIONS
using Unity.Burst;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // What the Burst walks of a TriangleBvh share (ProbeBurstRays, VisibilityBurstRays): the step from a node to its
    // children as TriangleBvh.OrderChildren takes it, and whether the kernel runs compiled. Called from their kernels, so
    // Burst compiles it with them.
    internal static unsafe class BurstBvh
    {
        // Of a node's children the ray enters within maxT, the nearer is walked first: the other goes on the stack first.
        // Equal entry distances take the left child first, as the managed walk does.
        internal static void PushNearerFirst(TriangleBvh.Node* nodes, in TriangleBvh.Node node, Vector3 origin, Vector3 dir, float maxT,
            int* stack, ref int top)
        {
            var l = nodes[node.left];
            var r = nodes[node.right];
            bool hitL = TriangleBvh.RayEntersAabb(origin, dir, l.bMin, l.bMax, maxT, out float tL);
            bool hitR = TriangleBvh.RayEntersAabb(origin, dir, r.bMin, r.bMax, maxT, out float tR);
            if (hitL && hitR)
            {
                bool leftFirst = tL <= tR;
                stack[top++] = leftFirst ? node.right : node.left;
                stack[top++] = leftFirst ? node.left : node.right;
            }
            else if (hitL) stack[top++] = node.left;
            else if (hitR) stack[top++] = node.right;
        }

        // 1 when the caller runs compiled by Burst, 0 in the managed fallback (BurstDiscard drops the call).
        internal static byte Native()
        {
            bool native = true;
            Managed(ref native);
            return (byte)(native ? 1 : 0);
        }

        [BurstDiscard]
        static void Managed(ref bool native) { native = false; }
    }
}
#endif
