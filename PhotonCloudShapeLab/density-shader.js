// Cloud density functions adapted from Photon v1.4, SixthSurge. See PHOTON-LICENSE.txt.
const densityShader = String.raw`#version 300 es
precision highp float;
precision highp int;
precision highp sampler3D;
uniform sampler2D noisetex;
uniform sampler3D SAMPLER_WORLEY_BUBBLY, SAMPLER_WORLEY_SWIRLEY;
uniform int layer, stage, section, worldDay;
uniform vec2 center, frameSize;
uniform ivec3 latticeSize;
uniform bool writeLattice;
uniform float domainAspect;
uniform float span, sliceHeight, world_age, temperature, humidity, weatherWind, rainStrength;
uniform float cloudSize, coverageScale, detail, windSpeed, windAngle, baseHeight, thickness;
uniform float curlAmount, ccCurl, ccSize, ccCoverage, day_factor, gain, nightAmount;
out vec4 fragment;
const float eps=1e-6, degree=0.0174532925199433, planet_radius=6371000.0;
const float golden_ratio=0.5+0.5*sqrt(5.0);
const vec3 cameraPosition=vec3(0);
#define CLOUDS_SCALE 10.0
#define rcp(x) (1.0/(x))
#define max0(x) max(x,0.0)
#define clamp01(x) clamp(x,0.0,1.0)
struct Weather {float temperature; float humidity; float wind;};
#define CLOUDS_CUMULUS_SIZE cloudSize
#define CLOUDS_CUMULUS_COVERAGE coverageScale
#define CLOUDS_CUMULUS_DETAIL_STRENGTH detail
#define CLOUDS_CUMULUS_WIND_SPEED windSpeed
#define CLOUDS_CUMULUS_WIND_ANGLE windAngle
#define CLOUDS_CUMULUS_CONGESTUS_SIZE cloudSize
#define CLOUDS_CUMULUS_CONGESTUS_COVERAGE coverageScale
#define CLOUDS_CUMULUS_CONGESTUS_DETAIL_STRENGTH detail
#define CLOUDS_CUMULUS_CONGESTUS_WIND_SPEED windSpeed
#define CLOUDS_CUMULUS_CONGESTUS_WIND_ANGLE windAngle
#define CLOUDS_ALTOCUMULUS_SIZE cloudSize
#define CLOUDS_ALTOCUMULUS_COVERAGE coverageScale
#define CLOUDS_ALTOCUMULUS_DETAIL_STRENGTH detail
#define CLOUDS_ALTOCUMULUS_WIND_SPEED windSpeed
#define CLOUDS_ALTOCUMULUS_WIND_ANGLE windAngle
#define CLOUDS_CIRRUS_SIZE cloudSize
#define CLOUDS_CIRRUS_COVERAGE coverageScale
#define CLOUDS_CIRRUS_DETAIL_STRENGTH detail
#define CLOUDS_CIRRUS_WIND_SPEED windSpeed
#define CLOUDS_CIRRUS_WIND_ANGLE windAngle
#define CLOUDS_CIRROCUMULUS_SIZE ccSize
#define CLOUDS_CIRROCUMULUS_COVERAGE ccCoverage
#define CLOUDS_CIRROCUMULUS_DETAIL_STRENGTH detail
#define CLOUDS_CIRROCUMULUS_WIND_SPEED windSpeed
#define CLOUDS_CIRROCUMULUS_WIND_ANGLE windAngle

#define CLOUDS_CIRRUS_DENSITY 0.5
#define CLOUDS_CIRROCUMULUS_DENSITY 1.0
#define CLOUDS_CIRRUS_CURL_STRENGTH (0.8*curlAmount)
#define CLOUDS_CIRROCUMULUS_CURL_STRENGTH ccCurl
#define CLOUDS_NOCTILUCENT_RARITY 0.7
#define CLOUDS_NOCTILUCENT_INTENSITY nightAmount
#define clouds_cumulus_radius (planet_radius+baseHeight)
#define clouds_cumulus_thickness thickness
#define clouds_cumulus_top_radius (planet_radius+baseHeight+thickness)
#define clouds_altocumulus_radius (planet_radius+baseHeight)
#define clouds_altocumulus_thickness thickness
#define clouds_altocumulus_top_radius (planet_radius+baseHeight+thickness)
#define clouds_cumulus_congestus_radius (planet_radius+baseHeight)
#define clouds_cumulus_congestus_thickness thickness
#define clouds_cumulus_congestus_top_radius (planet_radius+baseHeight+thickness)
const float clouds_cumulus_congestus_distance=30000.0, clouds_cumulus_congestus_end_distance=50000.0;
float sqr(float x) { return x * x; }
vec2 sqr(vec2 v) { return v * v; }
float cube(float x) { return x * x * x; }
float linear_step(float edge0, float edge1, float x) {
    return clamp01((x - edge0) / (edge1 - edge0));
}
float dampen(float x) {
    x = clamp01(x);
    return x * (2.0 - x);
}
float lift(float x, float amount) {
    return (x + x * amount) / (1.0 + x * amount);
}
float cubic_smooth(float x) { return sqr(x) * (3.0 - 2.0 * x); }
float pow4(float x) { return sqr(sqr(x)); }
float pow8(float x) { return sqr(pow4(x)); }
float pow1d5(float x) { return x * sqrt(x); }
float hash1(float p) {
    p = fract(p * .1031);
    p *= p + 33.33;
    p *= p + p;
    return fract(p);
}
vec2 hash2(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * vec3(.1031, .1030, .0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.xx + p3.yz) * p3.zy);
}
// from https://iquilezles.org/articles/gradientnoise/
vec2 perlin_gradient(vec2 coord) {
    vec2 i = floor(coord);
    vec2 f = fract(coord);

    vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec2 du = 30.0 * f * f * (f * (f - 2.0) + 1.0);

    vec2 g0 = hash2(i + vec2(0.0, 0.0));
    vec2 g1 = hash2(i + vec2(1.0, 0.0));
    vec2 g2 = hash2(i + vec2(0.0, 1.0));
    vec2 g3 = hash2(i + vec2(1.0, 1.0));

    float v0 = dot(g0, f - vec2(0.0, 0.0));
    float v1 = dot(g1, f - vec2(1.0, 0.0));
    float v2 = dot(g2, f - vec2(0.0, 1.0));
    float v3 = dot(g3, f - vec2(1.0, 1.0));

    return vec2(
        g0 + u.x * (g1 - g0) + u.y * (g2 - g0) + u.x * u.y * (g0 - g1 - g2 + g3)
        + // d/dx
        du * (u.yx * (v0 - v1 - v2 + v3) + vec2(v1, v2) - v0) // d/dy
    );
}

vec2 curl2D(vec2 coord) {
    vec2 gradient = perlin_gradient(coord);
    return vec2(gradient.y, -gradient.x);
}

struct CloudsParameters {
    // Cumulus congestus
    float cumulus_congestus_blend; // replaces layer 0
    // Volumetric layer 0
    vec2 l0_coverage;
    vec2 l0_detail_weights;
    vec2 l0_edge_sharpening;
    float l0_altitude_scale;
    float l0_cumulus_stratus_blend;
    float l0_extinction_coeff; // also applies for Cu Con
    float l0_scattering_coeff; // also applies for Cu Con
    float l0_shadow;
    // Volumetric layer 1
    vec2 l1_coverage;
    float l1_cumulus_stratus_blend;
    float l1_shadow;
    // Planar clouds
    float cirrus_amount;
    float cirrocumulus_amount;
    float noctilucent_amount;
    // Other
    float crepuscular_rays_amount;
};


CloudsParameters clouds_params;
float clouds_cumulus_congestus_blend(Weather weather, vec2 l0_coverage) {
    float temperature_weight = linear_step(0.5, 1.0, weather.temperature);
    float humidity_weight = linear_step(0.3, 0.9, weather.humidity);
    float wind_weight = sqr(weather.wind);
    float l0_high_coverage
        = linear_step(0.45, 0.5, dot(l0_coverage, vec2(0.66, 0.33)));

    return clamp01(
        1.5 * dampen(dampen(temperature_weight * humidity_weight * wind_weight))
        * (1.0 - l0_high_coverage)
    );
}

float clouds_l0_cumulus_stratus_blend(Weather weather) {
    float temperature_weight
        = dampen(linear_step(0.5, 1.0, 1.0 - weather.temperature));
    float wind_weight = dampen(1.0 - weather.wind);

    return clamp01(temperature_weight * wind_weight);
}

vec2 clouds_l0_coverage(Weather weather, float cumulus_congestus_blend) {
    // very high temperature -> lower coverage
    // higher humidity -> higher coverage
    float temperature_weight
        = 1.0 - 0.15 * linear_step(0.6, 1.0, weather.temperature);
    float humidity_weight
        = 0.4 * weather.humidity + 0.5 * sqr(weather.humidity);
    float stratus_sheet = sqr(clouds_l0_cumulus_stratus_blend(weather));
    vec2 local_variation = vec2(-0.1, 1.0) * (0.1 + 0.1 * weather.wind);

    return clamp01(
               temperature_weight * humidity_weight + local_variation
               + 0.3 * stratus_sheet
           )
        * CLOUDS_CUMULUS_COVERAGE;
}

vec2 clouds_l0_detail_weights(Weather weather, float cumulus_stratus_blend) {
    float wind_torn_factor
        = linear_step(0.66, 0.9, weather.wind) * (1.0 - cumulus_stratus_blend);

    return mix(vec2(0.33, 0.40) * (1.0 + 0.5 * wind_torn_factor),
               vec2(0.07, 0.10),
               vec2(sqr(cumulus_stratus_blend), cumulus_stratus_blend))
        * CLOUDS_CUMULUS_DETAIL_STRENGTH;
}

vec2 clouds_l0_edge_sharpening(Weather weather, float cumulus_stratus_blend) {
    return mix(vec2(3.0, 12.0), vec2(2.0, 7.0), sqr(cumulus_stratus_blend));
}

float clouds_l0_altitude_scale(Weather weather, vec2 coverage) {
    float dynamic_thickness
        = mix(0.5, 1.0, smoothstep(0.4, 0.6, dot(coverage, vec2(0.25, 0.75))));
    return 0.8 * rcp(dynamic_thickness * clouds_cumulus_thickness);
}

float clouds_l1_cumulus_stratus_blend(Weather weather) {
    float temperature_weight
        = linear_step(0.5, 0.66, 1.0 - weather.temperature);

    return cubic_smooth(temperature_weight);
}

vec2 clouds_l1_coverage(Weather weather, float cumulus_stratus_blend) {
    // Altocumulus: high humidity, high wind, not too high temperature
    vec2 coverage_ac = (linear_step(0.4, 1.0, weather.humidity) * 0.5 + 0.5)
        * linear_step(0.4, 0.66, weather.wind)
        * (linear_step(1.0, 0.8, weather.temperature)) * vec2(0.5, 1.5);

    // Altostratus: high wind, high humidity
    vec2 coverage_as
        = vec2(linear_step(0.25, 0.45, weather.wind * weather.humidity));

    return clamp01(mix(coverage_ac, coverage_as, cumulus_stratus_blend))
        * CLOUDS_ALTOCUMULUS_COVERAGE;
}

float clouds_cirrus_amount(Weather weather) {
    float temperature_weight = 0.6
        - 0.4 * sqr(linear_step(0.5, 0.9, weather.temperature))
        + 0.4 * (1.0 - linear_step(0.0, 0.2, weather.temperature));
    float humidity_weight
        = 1.0 - 0.5 * linear_step(0.5, 0.75, weather.humidity);

    return clamp01(
               0.5 * temperature_weight * humidity_weight + 0.5 * rainStrength
           )
        * CLOUDS_CIRRUS_COVERAGE;
}

float clouds_cirrocumulus_amount(Weather weather) {
    float temperature_weight
        = 1.0 - 0.3 * linear_step(0.5, 1.0, weather.temperature);
    float humidity_weight = 0.5 + 0.5 * linear_step(0.4, 1.0, weather.humidity);
    float wind_weight = pow1d5(weather.wind);

    return 0.8 * dampen(temperature_weight * humidity_weight * wind_weight)
        * CLOUDS_CIRROCUMULUS_COVERAGE;
}

float clouds_noctilucent_amount() {
    float intensity = hash1(fract(float(worldDay) * golden_ratio));
    intensity = linear_step(CLOUDS_NOCTILUCENT_RARITY, 1.0, intensity);

    return dampen(intensity) * CLOUDS_NOCTILUCENT_INTENSITY;
}

CloudsParameters get_clouds_parameters(Weather weather) {
    CloudsParameters params;

    // Shaping parameters

    // Volumetric layer 0 - cumulus/stratocumulus/stratus
    params.l0_cumulus_stratus_blend = clouds_l0_cumulus_stratus_blend(weather);
    params.l0_coverage
        = clouds_l0_coverage(weather, 0.0);
    params.l0_detail_weights
        = clouds_l0_detail_weights(weather, params.l0_cumulus_stratus_blend);
    params.l0_edge_sharpening
        = clouds_l0_edge_sharpening(weather, params.l0_cumulus_stratus_blend);
    params.l0_altitude_scale
        = clouds_l0_altitude_scale(weather, params.l0_coverage);

    // Volumetric layer 1 - altocumulus/altostratus/undulatus
    params.l1_cumulus_stratus_blend = clouds_l1_cumulus_stratus_blend(weather);
    params.l1_coverage
        = clouds_l1_coverage(weather, params.l1_cumulus_stratus_blend);

    // Planar clouds
    params.cirrus_amount = clouds_cirrus_amount(weather);
    params.cirrocumulus_amount = clouds_cirrocumulus_amount(weather);
    params.noctilucent_amount = clouds_noctilucent_amount();

    params.cumulus_congestus_blend
        = clouds_cumulus_congestus_blend(weather, params.l0_coverage);

    return params;
}
float clouds_cumulus_local_coverage(vec2 pos) {
    float wind_angle = CLOUDS_CUMULUS_WIND_ANGLE * degree;
    vec2 wind_velocity
        = CLOUDS_CUMULUS_WIND_SPEED * vec2(cos(wind_angle), sin(wind_angle));

    pos += cameraPosition.xz * CLOUDS_SCALE;
    pos += wind_velocity * world_age;

    // Sample noise
    vec2 p1 = (0.000002 / CLOUDS_CUMULUS_SIZE) * pos;
    vec2 p2 = (0.000027 / CLOUDS_CUMULUS_SIZE) * pos;
    vec2 noise = vec2(
        texture(noisetex, p1).x, // cloud coverage
        texture(noisetex, p2).w // cloud shape
    );

    // Compute cumulus coverage
    float coverage_cu = 0.0, coverage_st = 0.0;

    if (clouds_params.l0_cumulus_stratus_blend < 1.0 - eps) {
        coverage_cu = mix(
            clouds_params.l0_coverage.x,
            clouds_params.l0_coverage.y,
            noise.x
        );
        coverage_cu = linear_step(1.0 - coverage_cu, 1.0, noise.y);
    }

    // Compute stratus coverage
    if (clouds_params.l0_cumulus_stratus_blend > eps) {
        coverage_st = cubic_smooth(linear_step(
            0.9 - clouds_params.l0_coverage.x,
            1.0,
            2.0 * noise.x * clouds_params.l0_coverage.y
        ));
        coverage_st = 0.5 * coverage_st
            + 1.0 * coverage_st * linear_step(0.3, 0.6, noise.y);
        coverage_st = coverage_st / (coverage_st + 1.0);
    }

    return mix(
        coverage_cu,
        coverage_st,
        clouds_params.l0_cumulus_stratus_blend
    );
}


// Photon v1.4 / cumulus (stage exits are inspector taps)
float clouds_cumulus_altitude_shaping(float density, float altitude_fraction) {
    // Stratus shapes
    if (clouds_params.l0_cumulus_stratus_blend > eps) {
        density = mix(
            density,
            clamp01(
                density
                * dampen(
                    clamp01(2.0 * altitude_fraction)
                    * linear_step(0.0, 0.1, altitude_fraction)
                    * linear_step(0.0, 0.6, 1.0 - altitude_fraction)
                )
            ),
            clouds_params.l0_cumulus_stratus_blend
        );
    }

    // Carve egg shape
    density -= smoothstep(0.2, 1.0, altitude_fraction)
        * (0.6 - 0.3 * clouds_params.l0_cumulus_stratus_blend);

    // Reduce density at the bottom of the cloud
    density *= smoothstep(0.0, 0.2, altitude_fraction);

    return density;
}

float clouds_cumulus_density(vec3 pos) {
    float r = length(pos);

    if (r < clouds_cumulus_radius || r > clouds_cumulus_top_radius) {
        return 0.0;
    }

    float density = clouds_cumulus_local_coverage(pos.xz);


    // Altitude shaping

    float altitude_fraction
        = (r - clouds_cumulus_radius) * clouds_params.l0_altitude_scale;

    if (stage == 0) return density;
    density = clouds_cumulus_altitude_shaping(density, altitude_fraction);

    if (stage == 1) return density;
    if (density < eps) {
        return 0.0;
    }

    float wind_angle = CLOUDS_CUMULUS_WIND_ANGLE * degree;
    vec2 wind_velocity
        = CLOUDS_CUMULUS_WIND_SPEED * vec2(cos(wind_angle), sin(wind_angle));

    vec3 wind = vec3(wind_velocity * world_age, 0.0).xzy;

    pos.xz += cameraPosition.xz * CLOUDS_SCALE + wind.xz;

    // 3D worley noise for detail
    float worley_0
        = texture(SAMPLER_WORLEY_BUBBLY, (pos + 0.2 * wind) * 0.0009).x;
    float worley_1
        = texture(SAMPLER_WORLEY_SWIRLEY, (pos + 0.4 * wind) * 0.005).x;


    float detail_fade = 0.20 * smoothstep(0.85, 1.0, 1.0 - altitude_fraction)
        - 0.35 * smoothstep(0.05, 0.5, altitude_fraction) + 0.6;

    density -= clouds_params.l0_detail_weights.x * sqr(worley_0)
        * dampen(clamp01(1.0 - density));
    if (stage == 2) return max0(density);
    density -= clouds_params.l0_detail_weights.y * sqr(worley_1)
        * dampen(clamp01(1.0 - density)) * detail_fade;

    // Adjust density so that the clouds are wispy at the bottom and hard at the
    // top
    if (stage == 3) return max0(density);
    density = max0(density);
    density = lift(
        density,
        mix(clouds_params.l0_edge_sharpening.x,
            clouds_params.l0_edge_sharpening.y,
            altitude_fraction)
    );
    density *= 0.1 + 0.9 * smoothstep(0.2, 0.7, altitude_fraction);

    return density;
}


// Photon v1.4 / altocumulus (stage exits are inspector taps)
float clouds_altocumulus_altitude_shaping(
    float density,
    float altitude_fraction
) {
    // Carve egg shape
    density -= smoothstep(0.2, 1.0, altitude_fraction) * 0.6;

    // Reduce density at the bottom of the cloud
    density *= smoothstep(0.0, 0.2, altitude_fraction);

    return density;
}

float clouds_altocumulus_density(vec3 pos) {
    float wind_angle = CLOUDS_ALTOCUMULUS_WIND_ANGLE * degree;
    vec2 wind_velocity = CLOUDS_ALTOCUMULUS_WIND_SPEED
        * vec2(cos(wind_angle), sin(wind_angle));

    float r = length(pos);
    if (r < clouds_altocumulus_radius || r > clouds_altocumulus_top_radius) {
        return 0.0;
    }

    float dynamic_thickness
        = mix(0.5, 1.0, smoothstep(0.4, 0.6, clouds_params.l1_coverage.y));
    float altitude_fraction = 0.8 * (r - clouds_altocumulus_radius)
        * rcp(clouds_altocumulus_thickness * dynamic_thickness);

    pos.xz += cameraPosition.xz * CLOUDS_SCALE + wind_velocity * world_age;

    vec4 noise = vec4(
        // 2D noise for base shape and coverage
        texture(noisetex, (0.000005 / CLOUDS_ALTOCUMULUS_SIZE) * pos.xz + 0.01)
            .x, // cloud coverage
        texture(noisetex, (0.000047 / CLOUDS_ALTOCUMULUS_SIZE) * pos.xz + 0.3)
            .wx, // cloud shape
        texture(noisetex, (0.0001 / CLOUDS_ALTOCUMULUS_SIZE) * pos.xz + 0.6)
            .w // cloud detail
    );

    // altocumulus
    float density_ac = mix(
        clouds_params.l1_coverage.x,
        clouds_params.l1_coverage.y,
        dampen(noise.x)
    );
    density_ac = linear_step(sqr(1.0 - density_ac), 1.0, noise.y);
    float baseAc = density_ac;
    density_ac -= 1.9 * sqr(1.0 - noise.w) * dampen(clamp01(1.0 - density_ac));
    density_ac
        = clouds_altocumulus_altitude_shaping(density_ac, altitude_fraction);

    // altostratus

    float density_as = cubic_smooth(linear_step(
        0.9 - clouds_params.l1_coverage.x,
        1.0,
        2.0 * noise.x * clouds_params.l1_coverage.y
    ));
    density_as
        = 0.5 * density_as + 1.0 * density_as * linear_step(0.3, 0.6, noise.y);
    density_as = 0.5 * density_as + density_as * linear_step(0.3, 0.7, noise.z);
    density_as = density_as / (density_as + 1.0);
    if (stage == 0) return mix(baseAc, density_as, clouds_params.l1_cumulus_stratus_blend);
    density_as *= dampen(
        clamp01(2.0 * altitude_fraction)
        * linear_step(0.0, 0.1, altitude_fraction)
        * linear_step(0.0, 0.6, 1.0 - altitude_fraction)
    );
    density_as = clamp01(density_as);

    float density
        = mix(density_ac, density_as, clouds_params.l1_cumulus_stratus_blend);

    if (stage == 1) return max0(density);
    if (density < eps) {
        return 0.0;
    }

    vec3 wind = vec3(wind_velocity * world_age, 0.0).xzy;

    // 3D worley noise for detail
    float worley
        = texture(SAMPLER_WORLEY_SWIRLEY, (pos + 0.2 * wind) * 0.003).x;


    density -= (0.2 * CLOUDS_ALTOCUMULUS_DETAIL_STRENGTH) * sqr(worley)
        * dampen(clamp01(1.0 - density))
        * (1.0 - 0.85 * clouds_params.l1_cumulus_stratus_blend);

    // Adjust density so that the clouds are wispy at the bottom and hard at the
    // top
    vec2 edge_sharpening = mix(
        vec2(3.0, 14.0),
        vec2(2.0, 7.0),
        clouds_params.l1_cumulus_stratus_blend
    );
    if (stage == 2) return max0(density);
    density = max0(density);
    density = lift(
        density,
        mix(edge_sharpening.x, edge_sharpening.y, altitude_fraction)
    );
    if (stage == 3) return density;
    density *= 0.1 + 0.9 * smoothstep(0.2, 0.7, altitude_fraction);

    return density;
}


// Photon v1.4 / cumulus_congestus (stage exits are inspector taps)
float clouds_cumulus_congestus_altitude_shaping(
    float density,
    float altitude_fraction
) {
    // Carve egg shape
    density -= sqr(linear_step(0.3, 1.0, altitude_fraction))
        * clamp01(1.0 - 0.2 * clouds_params.cumulus_congestus_blend);

    // Reduce density at the top and bottom of the cloud
    density *= smoothstep(0.0, 0.1, altitude_fraction);
    density *= smoothstep(0.0, 0.1, 1.0 - altitude_fraction);

    return density;
}

float clouds_cumulus_congestus_density(vec3 pos) {
    float wind_angle = CLOUDS_CUMULUS_WIND_ANGLE * degree;
    vec2 wind_velocity
        = CLOUDS_CUMULUS_WIND_SPEED * vec2(cos(wind_angle), sin(wind_angle));

    float r = length(pos);
    if (r < clouds_cumulus_congestus_radius
        || r > clouds_cumulus_congestus_top_radius) {
        return 0.0;
    }

    float altitude_fraction = (r - clouds_cumulus_congestus_radius)
        * rcp(clouds_cumulus_congestus_thickness);
    float distance_fraction = linear_step(
        clouds_cumulus_congestus_distance,
        clouds_cumulus_congestus_end_distance,
        length(pos.xz)
    );

    pos.xz += cameraPosition.xz * CLOUDS_SCALE;

    // 2D noise for base shape and coverage
    float noise
        = texture(
              noisetex,
              (0.000003 / CLOUDS_CUMULUS_CONGESTUS_SIZE)
                  * (pos.xz
                     + wind_velocity
                         * (world_age + 50.0 * sqr(altitude_fraction)))
        )
              .w;

    float density = 1.5
        * sqr(linear_step(
            0.75
                - 0.15
                    * clamp01(
                        clouds_params.cumulus_congestus_blend
                        * CLOUDS_CUMULUS_CONGESTUS_COVERAGE
                    ),
            1.0,
            sqrt(noise)
        ));
    if (stage == 0) return density;
    density
        = clouds_cumulus_congestus_altitude_shaping(density, altitude_fraction);
    density *= 4.0 * distance_fraction * (1.0 - distance_fraction);
    density *= linear_step(0.0, 0.3, clouds_params.cumulus_congestus_blend);

    if (stage == 1) return density;
    if (density < eps) {
        return 0.0;
    }

    // Curl noise used to warp the 3D noise into swirling shapes
    vec3 wind = vec3(wind_velocity * world_age, 0.0).xzy;

    // 3D worley noise for detail
    float worley_0
        = texture(SAMPLER_WORLEY_SWIRLEY, (pos + 0.2 * wind) * 0.00005).x;
    float worley_1
        = texture(SAMPLER_WORLEY_SWIRLEY, (pos + 0.4 * wind) * 0.00023).x;


    float detail_fade = 0.20 * smoothstep(0.85, 1.0, 1.0 - altitude_fraction)
        - 0.35 * smoothstep(0.05, 0.5, altitude_fraction) + 0.8;

    density -= (7.0 * CLOUDS_CUMULUS_CONGESTUS_DETAIL_STRENGTH)
        * sqr(clamp01(1.0 - density)) * cube(worley_0) * sqr(altitude_fraction);
    if (stage == 2) return max0(density);
    density -= (0.2 * CLOUDS_CUMULUS_CONGESTUS_DETAIL_STRENGTH) * sqr(worley_1)
        * dampen(clamp01(1.0 - density))
        * dampen(dampen(clamp01(detail_fade + 0.5 * sqr(altitude_fraction))));

    // Adjust density so that the clouds are wispy at the bottom and hard at the
    // top
    if (stage == 3) return max0(density);
    density = max0(density);
    density = lift(clamp01(density), mix(2.0, 10.0, altitude_fraction));
    density *= sqr(linear_step(0.0, 0.5, altitude_fraction));

    return density;
}


// Photon v1.4 / cirrus (stage exits are inspector taps)
float clouds_cirrus_density(vec2 coord, float altitude_fraction) {
    float wind_angle = CLOUDS_CIRRUS_WIND_ANGLE * degree;
    vec2 wind_velocity
        = CLOUDS_CIRRUS_WIND_SPEED * vec2(cos(wind_angle), sin(wind_angle));

    coord = coord + cameraPosition.xz * CLOUDS_SCALE;
    coord = coord + wind_velocity * world_age;

    vec2 curl = curl2D(0.00002 * coord) * 0.5 + curl2D(0.00004 * coord) * 0.25
        + curl2D(0.00008 * coord) * 0.125;

    float height_shaping = 1.0 - abs(1.0 - 2.0 * altitude_fraction);

    // Cirrus

    float density_cirrus = 0.7
            * texture(
                  noisetex,
                  (0.000001 / CLOUDS_CIRRUS_SIZE) * coord
                      + (0.004 * CLOUDS_CIRRUS_CURL_STRENGTH) * curl
            )
                  .x
        + 0.3
            * texture(
                  noisetex,
                  (0.000008 / CLOUDS_CIRRUS_SIZE) * coord
                      + (0.008 * CLOUDS_CIRRUS_CURL_STRENGTH) * curl
            )
                  .x;
    density_cirrus
        = linear_step(0.7 - clouds_params.cirrus_amount, 1.0, density_cirrus);

    if (stage == 0) return density_cirrus;
    vec2 detail_coord = coord;

    float detail_amplitude = 0.2;
    float detail_frequency = 0.00002;
    float curl_strength = 0.1 * CLOUDS_CIRRUS_CURL_STRENGTH;

    for (int i = 0; i < 4; ++i) {
        float detail
            = texture(
                  noisetex,
                  detail_coord * detail_frequency + curl * curl_strength
            )
                  .x;

        density_cirrus -= detail * detail_amplitude;

        detail_amplitude *= 0.6;
        detail_frequency *= 2.0;
        curl_strength *= 4.0;

        detail_coord += 0.3 * wind_velocity * world_age;
    }

    if (stage == 1) return max0(density_cirrus);
    density_cirrus = mix(1.0, 0.75, day_factor) * cube(max0(density_cirrus))
        * sqr(height_shaping) * CLOUDS_CIRRUS_DENSITY;

    if (stage == 2) return density_cirrus;
    // Cirrocumulus

    float coverage = texture(
                         noisetex,
                         (0.0000026 / CLOUDS_CIRROCUMULUS_SIZE) * coord + 0.25
    )
                         .w;
    coverage = 5.0
        * linear_step(0.25, 0.9, clouds_params.cirrocumulus_amount * coverage);

    float density_cirrocumulus
        = dampen(texture(
                     noisetex,
                     (0.000025 * rcp(CLOUDS_CIRROCUMULUS_SIZE)) * coord
                         + (0.033 * CLOUDS_CIRROCUMULUS_CURL_STRENGTH) * curl
        )
                     .w);
    density_cirrocumulus
        = linear_step(1.0 - coverage, 1.0, density_cirrocumulus);

    vec2 curl_cc = curl2D(0.001 * coord);

    density_cirrocumulus
        -= sqr(texture(
                   noisetex,
                   coord * 0.00005
                       + (0.003 * CLOUDS_CIRROCUMULUS_CURL_STRENGTH) * curl_cc
           )
                   .y)
        * (CLOUDS_CIRROCUMULUS_DETAIL_STRENGTH * 1.0);
    density_cirrocumulus
        -= sqr(texture(
                   noisetex,
                   coord * 0.0002
                       + (0.007 * CLOUDS_CIRROCUMULUS_CURL_STRENGTH) * curl_cc
           )
                   .y)
        * (CLOUDS_CIRROCUMULUS_DETAIL_STRENGTH * 0.5);
    density_cirrocumulus
        -= sqr(texture(
                   noisetex,
                   coord * 0.0008
                       + (0.03 * CLOUDS_CIRROCUMULUS_CURL_STRENGTH) * curl_cc
           )
                   .y)
        * (CLOUDS_CIRROCUMULUS_DETAIL_STRENGTH * 0.1);

    density_cirrocumulus = max0(density_cirrocumulus);

    density_cirrocumulus = 0.25 * pow4(max0(density_cirrocumulus))
        * height_shaping * CLOUDS_CIRROCUMULUS_DENSITY;

    if (stage == 3) return density_cirrocumulus;
    return density_cirrus + density_cirrocumulus;
}


// Photon v1.4 / noctilucent (stage exits are inspector taps)
float clouds_noctilucent_density(vec2 coord, vec3 ray_dir) {
    coord *= 0.25;

    vec2 curl = curl2D(0.00002 * coord) * 0.5 + curl2D(0.00004 * coord) * 0.25
        + curl2D(0.00008 * coord) * 0.125;

    float density = dampen(texture(noisetex, 0.000001 * coord + 0.02 * curl).y);

    if (stage == 0) return density;
    float detail_amplitude = 0.3;
    float detail_frequency = 0.00001;
    float curl_strength = 0.05;

    for (int i = 0; i < 4; ++i) {
        float detail
            = texture(noisetex, coord * detail_frequency + curl * curl_strength)
                  .y;

        density += detail * detail_amplitude;

        detail_amplitude *= 0.5;
        detail_frequency *= 1.5;
        curl_strength *= 4.0;
    }

    if (stage == 1) return density;
    float highlight
        = dampen(texture(noisetex, 0.000004 * coord + 0.02 * curl).y);
    highlight
        -= (1.0 - texture(noisetex, 0.000014 * coord + 0.05 * curl).y) * 0.15;

    if (stage == 2) return max0(highlight);
    density += 2.0 * pow8(max0(highlight));

    if (stage == 3) return sqr(max0(density));
    return sqr(max0(density)) * clouds_params.noctilucent_amount;
}


void main() {
    vec2 uv = gl_FragCoord.xy / frameSize;
    vec2 plane = center + (uv - 0.5) * span * vec2(1.0, frameSize.y/frameSize.x);
    float h = sliceHeight;
    if (section == 1) {
        plane.y = center.y;
        h = uv.y;
    }
    // Store a regular lattice in a 2D atlas for mesh extraction.
    if (writeLattice) {
        ivec2 pixel = ivec2(gl_FragCoord.xy);
        ivec3 cell = ivec3(pixel.x % latticeSize.x, pixel.y, pixel.x / latticeSize.x);
        vec3 coord = vec3(cell) / vec3(latticeSize - 1);
        plane = center + (coord.xz - 0.5) * span * vec2(1.0, domainAspect);
        h = coord.y;
    }
    // Sample on a constant-radius shell (or a radial vertical section).
    float radius = planet_radius + baseHeight + h * thickness;
    vec3 pos = vec3(plane.x, sqrt(max(0.0, radius*radius-dot(plane,plane))), plane.y);
    clouds_params = get_clouds_parameters(Weather(temperature, humidity, weatherWind));
    float density;
    if (layer == 0) density = clouds_cumulus_density(pos);
    else if (layer == 1) density = clouds_altocumulus_density(pos);
    else if (layer == 2) density = clouds_cumulus_congestus_density(pos);
    else if (layer == 3) density = clouds_cirrus_density(plane,h);
    else density = clouds_noctilucent_density(plane,vec3(0.0,1.0,0.0));
    if (writeLattice) {
        float packedValue = floor(clamp(density,0.0,1.0)*65535.0+0.5);
        fragment = vec4(floor(packedValue/256.0),mod(packedValue,256.0),0.0,255.0)/255.0;
        return;
    }
    // Display transfer only. This never feeds back into cloud density.
    float value = clamp(density*gain,0.0,1.0);
    fragment = vec4(mix(vec3(0.075,0.145,0.205),vec3(0.972,0.977,0.95),value),1.0);
}
`;
