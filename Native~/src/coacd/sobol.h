// sobol.h
// The one call CoACD makes for evenly spread points, answered by sobol.cpp beside it. It stands in for the file of the
// same name in CoACD's sources, which is under the GNU LGPL and is not compiled.
#pragma once

/// The next point of the two-dimensional Sobol sequence: values of the point with number *seed, which goes up by one.
/// Only two dimensions are there: with any other count nothing is written.
void i4_sobol(int dim_num, int* seed, float quasi[]);
