// SerializedReferences.cs — Which serialized values a search for object references can step over.

using System.Collections.Generic;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A walk through every property of a component goes through the elements of its arrays one by one, and a component may
    /// hold a pathfinding graph's bytes or a point cloud: <see cref="NoneIn"/> says of an array that no element can hold an
    /// object reference, so that the walk steps over it whole.
    /// </summary>
    internal static class SerializedReferences
    {
        // Judged by the kinds of the first element's properties, never by a type name: a user type may be called Bounds.
        static readonly HashSet<SerializedPropertyType> PlainKinds = new HashSet<SerializedPropertyType>
        {
            SerializedPropertyType.Integer, SerializedPropertyType.Boolean, SerializedPropertyType.Float,
            SerializedPropertyType.String, SerializedPropertyType.Color, SerializedPropertyType.LayerMask,
            SerializedPropertyType.Enum, SerializedPropertyType.Vector2, SerializedPropertyType.Vector3,
            SerializedPropertyType.Vector4, SerializedPropertyType.Rect, SerializedPropertyType.ArraySize,
            SerializedPropertyType.Character, SerializedPropertyType.AnimationCurve, SerializedPropertyType.Bounds,
            SerializedPropertyType.Gradient, SerializedPropertyType.Quaternion, SerializedPropertyType.FixedBufferSize,
            SerializedPropertyType.Vector2Int, SerializedPropertyType.Vector3Int, SerializedPropertyType.RectInt,
            SerializedPropertyType.BoundsInt, SerializedPropertyType.Hash128,
        };

        /// <summary>
        /// Whether <paramref name="property"/> is a text or an array whose elements hold no reference, so that
        /// <see cref="SerializedProperty.Next"/> need not enter it. False for any other property.
        /// </summary>
        internal static bool NoneIn(SerializedProperty property)
        {
            if (property.propertyType == SerializedPropertyType.String) return true;
            return property.isArray && (property.arraySize == 0 || IsPlain(property.GetArrayElementAtIndex(0)));
        }

        // Whether a value holds no reference of any kind: its own kind is plain, and so is every property under it, the first
        // element standing for its array (every element of an array is of one type).
        static bool IsPlain(SerializedProperty value)
        {
            if (value.propertyType != SerializedPropertyType.Generic) return PlainKinds.Contains(value.propertyType);
            using var end = value.GetEndProperty();
            using var it = value.Copy();
            bool enter = true;
            while (it.Next(enter) && !SerializedProperty.EqualContents(it, end))
            {
                enter = it.propertyType != SerializedPropertyType.String && !it.isArray;
                // An empty array in the first element tells nothing of the same array in the others.
                bool plain = enter
                    ? it.propertyType == SerializedPropertyType.Generic || PlainKinds.Contains(it.propertyType)
                    : it.propertyType == SerializedPropertyType.String || (it.arraySize > 0 && IsPlain(it.GetArrayElementAtIndex(0)));
                if (!plain) return false;
            }
            return true;
        }
    }
}
