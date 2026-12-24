// wide.h as a library over the managed tree's arrays.
#include "wide.h"
API void* meshLabRaysCreateFromTree(const Node2* n, const int* order, const V3* v, const int* t, int triangles, int) { return new Wide(n, order, v, t, triangles); }
BATCHES(Wide)
