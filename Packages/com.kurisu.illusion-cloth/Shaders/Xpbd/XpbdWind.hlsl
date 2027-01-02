#ifndef XPBD_WIND_INCLUDED
#define XPBD_WIND_INCLUDED

// Acceleration in xyz, its length in w.
float4 _Wind;
// Gust, flutter, phase.
float3 _WindShape;

float WindWave(float3 q)
{
    return .5 * sin(q.x) + .3 * sin(1.73 * q.x + 1.1 * q.y + 1.3) + .2 * sin(2.91 * q.x - 1.7 * q.z + 4.1);
}

// Waves travel downwind, so a sheet ripples from its anchor to its free end.
float3 WindAt(float3 position)
{
    const float frequency = 6;
    float3 direction = _Wind.xyz / _Wind.w;
    float3 side = normalize(cross(direction, abs(direction.y) < .9 ? float3(0, 1, 0) : float3(1, 0, 0)));
    float3 lift = cross(side, direction);
    float2 across = float2(dot(position, side), dot(position, lift));
    float travel = frequency * dot(position, direction) - _WindShape.z;
    float gust = WindWave(float3(.35 * travel, 1.5 * across));
    float sway = WindWave(float3(travel + 2 * across.x, 3 * across.yx));
    float heave = WindWave(float3(.8 * travel + 2.4 * across.y + 7, 3 * across));
    return _Wind.w * (direction * max(0, 1 + _WindShape.x * gust) + _WindShape.y * (side * sway + lift * heave));
}

#endif
