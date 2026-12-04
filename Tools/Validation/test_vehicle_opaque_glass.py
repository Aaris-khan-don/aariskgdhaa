#!/usr/bin/env python3
"""Protect opaque glazed treatment of legacy and final production car windows.

Static vehicle-material contract only; not an Android FPS or visual benchmark.
"""
from pathlib import Path
import unittest
import math
import re

ROOT = Path(__file__).resolve().parents[2]
WORLD = (ROOT / 'Assets/AarisWorld/Scripts/AarisVehicleWorld.cs').read_text('utf-8')
GLAZING = (ROOT / 'Assets/Resources/AarisVehicleGlazing.shader').read_text('utf-8')
ANDROID_QA = (ROOT / 'Assets/AarisWorld/Editor/AarisVehicleFleetAndroidShaderQA.cs').read_text('utf-8')

class LegacyAutomotiveGlass(unittest.TestCase):
    def test_legacy_glass_has_no_transparency_overdraw(self):
        snippet = WORLD.split('            if (glass)\n', 1)[1].split(
            '            else if (headlight || taillight)', 1)[0]
        for expected in ('smoked.a = 1f;', '"RenderType", "Opaque"',
                         '"_Surface", 0f', 'UnityEngine.Rendering.BlendMode.One',
                         'UnityEngine.Rendering.BlendMode.Zero',
                         '"_ZWrite", 1f',
                         'result.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");',
                         'UnityEngine.Rendering.RenderQueue.Geometry',
                         'result.SetFloat("_Smoothness", .84f)'):
            self.assertIn(expected, snippet)
        for forbidden in ('"RenderType", "Transparent"',
                          'result.EnableKeyword("_SURFACE_TYPE_TRANSPARENT")',
                          'RenderQueue.Transparent', 'new Material(', 'renderer.material'):
            self.assertNotIn(forbidden, snippet)

    def test_all_vehicle_glass_uses_bounded_analytic_coat(self):
        dedicated = WORLD.split(
            'private static void ConfigureOpaqueVehicleGlass(Material material)', 1
        )[1].split('private Material AuthoredUrpMaterial(', 1)[0]
        legacy = WORLD.split('            if (glass)\n', 1)[1].split(
            '            else if (headlight || taillight)', 1)[0]
        for section, prefix in ((dedicated, 'material'), (legacy, 'result')):
            self.assertIn('UseSubjectReflections(' + prefix + ');', section)
            self.assertIn(
                prefix + '.SetFloat("_ClearCoatMask", .72f);', section)
            self.assertIn(
                prefix + '.SetFloat("_ClearCoatSmoothness", .94f);', section)
            self.assertIn(
                prefix + '.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");', section)
            self.assertNotIn('RenderQueue.Transparent', section)
            self.assertNotIn('renderer.material', section)
        self.assertIn('material.DisableKeyword("_CLEARCOAT");', dedicated)
        self.assertIn('material.DisableKeyword("_CLEARCOATMAP");', dedicated)

    def test_native_urp_imports_still_keep_source_surface(self):
        section = WORLD.split('private Material AuthoredUrpMaterial(', 1)[1].split(
            'Shader shader = Shader.Find(', 1)[0]
        self.assertIn('source.shader.name == "Universal Render Pipeline/Lit"', section)
        self.assertIn('bool separateGlass', section)
        self.assertIn('return source;', section)
        self.assertIn('new Material(source)', section)
        self.assertIn('authoredMaterialCache[source] = polished;', section)

    def test_final_fleet_glazing_is_one_opaque_depth_writing_surface(self):
        self.assertIn('"Queue" = "Geometry" "RenderType" = "Opaque"', GLAZING)
        self.assertEqual(GLAZING.count('"LightMode" = "UniversalForwardOnly"'), 1)
        forward = GLAZING.split('Name "Glazing"', 1)[1].split('ENDHLSL', 1)[0]
        for required in ('Blend Off', 'ZWrite On', 'Cull Back',
                         'return half4(MixFog(glazed, input.normalFog.w), 1.0h);',
                         'fwidth(horizonY)', 'half3 glazed = lerp(smoked, reflected, fresnel);'):
            self.assertIn(required, forward)
        for forbidden in ('Transparent', 'OneMinusSrcAlpha', 'ZWrite Off',
                          'SAMPLE_TEXTURE', '_CameraOpaqueTexture', 'clip('):
            self.assertNotIn(forbidden, GLAZING)
        fit = WORLD.split('private void FitAuthoredGlazing(', 1)[1].split(
            'private void ApplyAuthoredMaterials(', 1)[0]
        for vehicle in ('Hatchback', 'SUV', 'GT', 'Utility'):
            self.assertIn('case "' + vehicle + '"', fit)
        self.assertIn('if (glazingMaterial == null)', fit)
        self.assertIn('renderer.SetSharedMaterials(buildMaterialSlots);', fit)
        self.assertNotIn('CreatePrimitive', fit)
        self.assertNotIn('renderer.material', fit)

    def test_high_sky_reflection_has_bounded_contrast_without_fresnel_boost(self):
        forward = GLAZING.split('Name "Glazing"', 1)[1].split('ENDHLSL', 1)[0]
        self.assertIn('fwidth(upperSky)', forward)
        self.assertIn('half fresnel = 0.075h + 0.845h * edge2 * edge2 * edge;', forward)
        self.assertIn('skyEdgeCenter - skyEdgeWidth', forward)
        self.assertIn('skyEdgeCenter + skyEdgeWidth, upperSky', forward)
        center = float(re.search(r'half skyEdgeCenter = ([.0-9]+)h;', forward).group(1))
        width = float(re.search(r'half skyEdgeWidth = ([.0-9]+)h \+ min', forward).group(1))
        slope = float(re.search(r'half upperSky = reflection.x \+ ([.0-9]+)h \* reflection.y', forward).group(1))
        colors = tuple(map(float, re.search(
            r'half3 daylight = lerp\(half3\(([.0-9]+)h, ([.0-9]+)h, ([.0-9]+)h\),\s*'
            r'half3\(([.0-9]+)h, ([.0-9]+)h, ([.0-9]+)h\), skyEdge\)', forward).groups()))
        self.assertGreater(width, 0)
        self.assertTrue(all(0 <= x <= 1 for x in colors))
        # Measured GT front-view reflection extrema and N.V from the original
        # pane transformed through the production import/body scales. No image
        # threshold is replaced; native captures still judge the full result.
        luminances = []
        for rx, ry, nov in ((.6225,.7571,.581), (.5552,.8031,.604), (.497,.844,.653)):
            t = min(1, max(0, (rx + slope * ry - center + width) / (2 * width)))
            t = t * t * (3 - 2 * t)
            daylight = tuple(a * (1-t) + b*t for a,b in zip(colors[:3], colors[3:]))
            fresnel = .075 + .845 * (1-nov) ** 5
            glazed = tuple(.45*a*(1-fresnel) + b*fresnel for a,b in
                           zip((.009,.014,.017), daylight))
            luminances.append(sum(x*w for x,w in zip(glazed,(.2126,.7152,.0722))))
            self.assertTrue(all(math.isfinite(x) and .002 < x < .09 for x in glazed))
        self.assertGreater(max(luminances) - min(luminances), .02)

    def test_opaque_glazing_has_urp_depth_companions_with_same_culling(self):
        # A forward-only opaque shader must also survive URP depth priming and
        # camera normal prepasses. Compilation and actual pixels are separate QA.
        self.assertEqual(GLAZING.count('CBUFFER_START(UnityPerMaterial)'), 1)
        self.assertEqual(GLAZING.count('half4 _TransmissionTint;'), 1)
        self.assertIn('HLSLINCLUDE', GLAZING)
        for name, mode in (('DepthOnly', 'DepthOnly'), ('DepthNormals', 'DepthNormalsOnly')):
            section = GLAZING.split('Name "' + name + '"', 1)[1].split('ENDHLSL', 1)[0]
            for required in ('"LightMode" = "' + mode + '"', 'Blend Off',
                             'ZWrite On', 'Cull Back', '#pragma multi_compile_instancing'):
                self.assertIn(required, section)
        self.assertIn('Shaders/DepthNormalsPass.hlsl', GLAZING)
        self.assertIn('ShaderLibrary/RenderingLayers.hlsl', GLAZING)
        self.assertIn('#pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT', GLAZING)
        self.assertNotIn('Name "ShadowCaster"', GLAZING)

    def test_android_gate_covers_depth_without_counting_it_as_glass_reflection(self):
        for required in ('"DepthOnly", "DepthNormalsOnly"',
                         'forward.declaration.passIndex + "|"',
                         'CollectGlazingDepthRequests(material, origin)',
                         'depthCoverage.instancedDepthOnly && depthCoverage.instancedDepthNormals',
                         'depthCoverage.plainNormalPacking && depthCoverage.octahedralNormalPacking',
                         'program.shader == GlazingShader && program.lightMode == "UniversalForwardOnly"',
                         'material.renderQueue <= (int)RenderQueue.GeometryLast',
                         'Need(depthOnlyEnabled && depthNormalsEnabled',
                         'material.GetShaderPassEnabled(depth.declaration.lightMode)',
                         'material.FindPass("DepthNormals") >= 0 && material.GetShaderPassEnabled("DepthNormalsOnly")',
                         'CompileVariant(ShaderType.Vertex, request.keywords, platform, BuildTarget.Android)'):
            self.assertIn(required, ANDROID_QA)
        # FindPass addresses the ShaderLab Name, whereas pass-enabled state is
        # keyed by LightMode. Confusing them misses a disabled normal prepass.
        self.assertNotIn('material.GetShaderPassEnabled(depth.pass.Name)', ANDROID_QA)
        self.assertNotIn('material.GetShaderPassEnabled("DepthNormals")', ANDROID_QA)

if __name__ == '__main__':
    unittest.main()
