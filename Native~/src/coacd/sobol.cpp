// sobol.cpp
// The Sobol sequence in two dimensions, written from its definition (I. M. Sobol, 1967; in Gray code order, I. A.
// Antonov and V. M. Saleev, 1979). Point n is the exclusive or of the direction numbers at the bits set in n's Gray
// code. In the first dimension number k is 2^-k. In the second, of the polynomial x + 1, each is the one before it
// exclusive-or half of itself: 1/2, 3/4, 5/8, 15/16...
#include "sobol.h"

#include <cstdint>

void i4_sobol(int dim_num, int* seed, float quasi[]) {
    if (dim_num != 2) return;
    const uint32_t number = *seed > 0 ? (uint32_t)*seed : 0;
    uint32_t first = 0, second = 0;
    uint32_t direction = 1u << 31, half = 1u << 31;
    for (uint32_t gray = number ^ (number >> 1); gray != 0; gray >>= 1) {
        if (gray & 1) {
            first ^= half;
            second ^= direction;
        }
        half >>= 1;
        direction ^= direction >> 1;
    }
    // 24 bits, all a float can tell apart, so no value rounds up to 1.
    quasi[0] = (float)(first >> 8) / 16777216.f;
    quasi[1] = (float)(second >> 8) / 16777216.f;
    *seed = (int)number + 1;
}
