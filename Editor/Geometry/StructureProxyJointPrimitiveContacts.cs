using System;
using System.Threading;
using UnityEngine;
using Budget = SashaRX.UnityMeshLab.StructureProxyExactGeometry.WorkBudget;
using Rejected = SashaRX.UnityMeshLab.StructureProxyExactGeometry.ProofRejectedException;

namespace SashaRX.UnityMeshLab
{
    internal static partial class StructureProxyProfileIntersections
    {
        /// <summary>Joint whole-primitive contacts. Both original and new intersections with the
        /// actual retained assembly must lie on the other version's surface. No near-contact
        /// or material claim is made. Positive-area external overlap fails closed.</summary>
        internal static Result CertifyJointStructuralContacts(Vector3[] originalVertices,int[] originalIndices,
            Vector3[] candidateVertices,int[] candidateIndices,Vector3[] retainedVertices,int[] retainedIndices,
            int maxWork,CancellationToken token=default)
        {
            if(maxWork<=0)return new Result(false,0,"Invalid work budget.");
            var budget=new Budget(maxWork,token);
            try {
                var original=ReadMesh(originalVertices,originalIndices,budget);
                var candidate=ReadMesh(candidateVertices,candidateIndices,budget);
                ValidateCandidate(candidate,budget);
                if(retainedIndices==null||retainedVertices==null)throw new Rejected("Missing complete retained mesh.");
                if(retainedIndices.Length==0)return new Result(true,budget.Used,string.Empty);
                var retained=ReadMesh(retainedVertices,retainedIndices,budget);
                JointContactDirection(original,candidate,retained,budget,"Original external contact is lost.");
                JointContactDirection(candidate,original,retained,budget,"New external contact is introduced.");
                return new Result(true,budget.Used,string.Empty);
            } catch(Rejected ex){return new Result(false,budget.Used,ex.Message);}
            catch(InvalidOperationException ex)when(ex.InnerException is Rejected){return new Result(false,budget.Used,ex.InnerException.Message);}
        }
        static void JointContactDirection(Triangle[] tested,Triangle[] other,Triangle[] retained,Budget work,string reason)
        {
            foreach(var a in tested)foreach(var b in retained){work.Step();var contact=Intersect(a,b,work);if(contact==null)continue;
                if(contact.Area)throw new Rejected("Positive-area primitive/retained overlap.");
                if(!AbsorptionCoveredBySurface(contact.Span,other,work))throw new Rejected(reason);}
        }
    }
}
