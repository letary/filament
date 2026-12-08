//------------------------------------------------------------------------------
// Directional light evaluation
//------------------------------------------------------------------------------

#if FILAMENT_QUALITY >= FILAMENT_QUALITY_HIGH
#define SUN_AS_AREA_LIGHT
#endif

vec3 sampleSunAreaLight(const vec3 lightDirection) {
#if defined(SUN_AS_AREA_LIGHT)
    if (frameUniforms.sun.w >= 0.0) {
        // simulate sun as disc area light
        float LoR = dot(lightDirection, shading_reflected);
        float d = frameUniforms.sun.x;
        highp vec3 s = shading_reflected - LoR * lightDirection;
        return LoR < d ?
                normalize(lightDirection * d + normalize(s) * frameUniforms.sun.y) : shading_reflected;
    }
#endif
    return lightDirection;
}

Light getDirectionalLight() {
    Light light;
    // note: lightColorIntensity.w is always premultiplied by the exposure
    light.colorIntensity = frameUniforms.lightColorIntensity;
    light.l = sampleSunAreaLight(frameUniforms.lightDirection);
    light.attenuation = 1.0;
    light.NoL = saturate(dot(shading_normal, light.l));
    light.channels = frameUniforms.lightChannels & 0xFF;
    return light;
}

void evaluateDirectionalLight(const MaterialInputs material,
        const PixelParams pixel, inout vec3 color) {

    Light light = getDirectionalLight();

    int channels = object_uniforms_flagsChannels & 0xFF;
    if ((light.channels & channels) == 0) {
        return;
    }

#if defined(MATERIAL_CAN_SKIP_LIGHTING)
    if (light.NoL <= 0.0) {
        return;
    }
#endif

    float visibility = 1.0;
#if defined(VARIANT_HAS_SHADOWING)
    if (light.NoL > 0.0) {
        float ssContactShadowOcclusion = 0.0;

        int cascade = getShadowCascade();
        bool cascadeHasVisibleShadows = bool(frameUniforms.cascades & ((1 << cascade) << 8));
        bool hasDirectionalShadows = bool(frameUniforms.directionalShadows & 1);
        if (hasDirectionalShadows && cascadeHasVisibleShadows) {
            highp vec4 shadowPosition = getShadowPosition(cascade);
            visibility = shadow(true, sampler0_shadowMap, cascade, shadowPosition, 0.0);
#if defined(MATERIAL_HAS_SHADOW_STRENGTH)
            applyShadowStrength(visibility, material.shadowStrength);
#endif
#if defined (FILAMENT_SHADOW_FAR_ATTENUATION)
            // shadow far attenuation
            highp vec3 v = getWorldPosition() - getWorldCameraPosition();
            // (viewFromWorld * v).z == dot(transpose(viewFromWorld), v)
            highp float z = dot(transpose(getViewFromWorldMatrix())[2].xyz, v);
            highp vec2 p = frameUniforms.shadowFarAttenuationParams;
            visibility = 1.0 - ((1.0 - visibility) * saturate(p.x - z * z * p.y));
#endif
        }
#if defined(LECODES_CONTACT_SHADOWS)   // lecodes 0070
        if ((frameUniforms.directionalShadows & 0x2) != 0 && visibility > 0.0) {
            if ((object_uniforms_flagsChannels & FILAMENT_OBJECT_CONTACT_SHADOWS_BIT) != 0) {
                ssContactShadowOcclusion = screenSpaceContactShadow(light.l);
            }
        }
#endif

        visibility *= 1.0 - ssContactShadowOcclusion;

        #if defined(MATERIAL_HAS_AMBIENT_OCCLUSION)
        // lecodes 0058: ambientOcclusion 0 is this engine's "IBL off" idiom (foliage, foliage-cards, foliage-impostor,
        // grass, lightmap). This block runs in the shadow-receiver variant only, so with ao 0 the sun on every crown
        // dropped to NoL² whenever the sun's shadow map was born and came back when it died (a baked level: only the
        // movers cast, the map comes and goes with the camera). No micro-shadow for ao 0; a textured ao is unchanged.
        if (material.ambientOcclusion > 0.0) {
            visibility *= computeMicroShadowing(light.NoL, material.ambientOcclusion);
        }
        #endif
#if defined(MATERIAL_CAN_SKIP_LIGHTING)
        if (visibility <= 0.0) {
            return;
        }
#endif
    }
#endif

#if MATERIAL_FEATURE_LEVEL > 0
    // lecodes 0029: the BAKED statics' shadow on a renderable with an ambient cube - the share of the sun's disc its place
    // sees, from the light grid. The statics then cast nothing in real time and the shadow map holds the movers only.
    if (object_uniforms_ambientCube[6].yz == vec2(7885.0, -7885.0)) {
        visibility *= object_uniforms_ambientCube[6].w;
    }
#endif

#if defined(MATERIAL_HAS_CUSTOM_SURFACE_SHADING)
    color.rgb += customSurfaceShading(material, pixel, light, visibility);
#else
    color.rgb += surfaceShading(pixel, light, visibility);
#endif
}

//------------------------------------------------------------------------------
// Extra directional lights evaluation
//
// Directional lights in addition to the dominant one. These are evaluated
// without shadows and without the sun disc.
//------------------------------------------------------------------------------

void evaluateExtraDirectionalLights(const MaterialInputs material,
        const PixelParams pixel, inout vec3 color) {
    int channels = object_uniforms_flagsChannels & 0xFF;
    // RUNTIME_CONFIG_HAS_EXTRA_DIRECTIONAL_LIGHTS is a dynamic specialization constant,
    // set automatically when the scene contains more than one directional light. It is
    // false by default, in which case this function compiles away entirely.
    if (!RUNTIME_CONFIG_HAS_EXTRA_DIRECTIONAL_LIGHTS) {
        return;
    }
    // At feature level 0, GLSL ES 1.00 only guarantees support for loops with a constant
    // bound, and only allows indexing a uniform array with such a loop's index, so we
    // iterate over the maximum and guard the body with the actual count. At higher feature
    // levels the loop is simply bounded by the count.
#if MATERIAL_FEATURE_LEVEL == 0
    for (int i = 0; i < CONFIG_MAX_EXTRA_DIRECTIONAL_LIGHTS; i++) {
        if (i < frameUniforms.extraLightCount) {
#else
    for (int i = 0; i < frameUniforms.extraLightCount; i++) {
#endif
            Light light;
            // note: colorIntensity.w is always premultiplied by the exposure
            light.colorIntensity = frameUniforms.extraLightColorIntensity[i];
            light.l = frameUniforms.extraLightDirection[i].xyz;
            light.attenuation = 1.0;
            light.NoL = saturate(dot(shading_normal, light.l));
            // the channel mask fits in 8 bits, so the float conversion is exact
            light.channels = int(frameUniforms.extraLightDirection[i].w);

            if ((light.channels & channels) != 0) {
#if defined(MATERIAL_CAN_SKIP_LIGHTING)
                if (light.NoL > 0.0) {
#endif
                    float visibility = 1.0;
#if defined(VARIANT_HAS_SHADOWING) && defined(MATERIAL_HAS_AMBIENT_OCCLUSION)
                    // lecodes 0058: as the sun above - no micro-shadow for ao 0 (the IBL-off idiom)
                    if (material.ambientOcclusion > 0.0) {
                        visibility = computeMicroShadowing(light.NoL, material.ambientOcclusion);
                    }
#endif
#if defined(MATERIAL_HAS_CUSTOM_SURFACE_SHADING)
                    color.rgb += customSurfaceShading(material, pixel, light, visibility);
#else
                    color.rgb += surfaceShading(pixel, light, visibility);
#endif
#if defined(MATERIAL_CAN_SKIP_LIGHTING)
                }
#endif
            }
#if MATERIAL_FEATURE_LEVEL == 0
        }
#endif
    }
}
