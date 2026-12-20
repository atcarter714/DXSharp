#ifndef TemplateProject_INCLUDED
#define TemplateProject_INCLUDED
float3 SafeNormalize(float3 value) { return value*rsqrt(max(dot(value,value),1e-12)); }
#endif
