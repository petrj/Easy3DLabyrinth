using System.Numerics;

namespace MauiSilkOpenGL;

/// <summary>
/// Procedurally generates a fitted martial arts kimono (karate/judo gi: heavyweight white cotton
/// jacket with left-over-right stitched lapel collar, wide 3/4 sleeves, inner athletic undershirt
/// backing, black obi belt with front square knot and hanging tails, and loose ankle-length
/// trousers) tailored to a normalized character body mesh.
/// </summary>
internal static class LaboratoryKimonoGenerator
{
    public static bool ShouldDressInKimono(string assetPath)
    {
        var name = Path.GetFileNameWithoutExtension(assetPath);
        return name.StartsWith("fighter", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsOriginalOutfitNode(string nodeName, int meshOrdinal)
    {
        // Primary body mesh (always mesh 0, typically unnamed in HumanGen Web / MakeHuman exports).
        if (meshOrdinal == 0 || string.IsNullOrWhiteSpace(nodeName))
            return false;

        // Keep anatomical head/face/hair meshes intact; strip any baked-in clothing or footwear.
        if (nodeName.Contains("eye", StringComparison.OrdinalIgnoreCase) ||
            nodeName.Contains("lash", StringComparison.OrdinalIgnoreCase) ||
            nodeName.Contains("brow", StringComparison.OrdinalIgnoreCase) ||
            nodeName.Contains("teeth", StringComparison.OrdinalIgnoreCase) ||
            nodeName.Contains("tongue", StringComparison.OrdinalIgnoreCase) ||
            nodeName.Contains("hair", StringComparison.OrdinalIgnoreCase) ||
            nodeName.Contains("body", StringComparison.OrdinalIgnoreCase) ||
            nodeName.Contains("skin", StringComparison.OrdinalIgnoreCase) ||
            nodeName.Contains("head", StringComparison.OrdinalIgnoreCase) ||
            nodeName.Contains("mouth", StringComparison.OrdinalIgnoreCase) ||
            nodeName.Contains("nail", StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    public static (List<LaboratoryCharacterModel.SkinnedPrimitiveRaw> Primitives, LaboratoryCharacterTexture[] Textures) Generate(
        Vector3[] bodyPositions,
        Vector4[]? bodyJoints,
        Vector4[]? bodyWeights,
        bool hasEmbeddedSkins,
        string texturePrefix,
        float targetHeight,
        GraphicsQualitySettings quality)
    {
        var profile = BodyProfile.Measure(bodyPositions, targetHeight);
        var primitives = new List<LaboratoryCharacterModel.SkinnedPrimitiveRaw>(8);

        var fabricTexName = $"{texturePrefix}:kimono_fabric";
        var fabricNormName = quality.UseNormalMaps ? $"{texturePrefix}:kimono_fabric_normal" : null;
        var beltTexName = $"{texturePrefix}:kimono_belt";
        var beltNormName = quality.UseNormalMaps ? $"{texturePrefix}:kimono_belt_normal" : null;

        var texList = new List<LaboratoryCharacterTexture>(4);
        var fabricSize = Math.Clamp(quality.MaxCharacterTextureSize, 256, 512);
        var beltSize = Math.Clamp(quality.MaxCharacterTextureSize / 2, 128, 256);

        CreateKimonoFabricTextures(fabricSize, out var fabricPixels, out var fabricNormalPixels);
        texList.Add(new LaboratoryCharacterTexture(fabricTexName, fabricSize, fabricSize, fabricPixels));
        if (fabricNormName != null)
            texList.Add(new LaboratoryCharacterTexture(fabricNormName, fabricSize, fabricSize, fabricNormalPixels));

        CreateBlackBeltTextures(beltSize, out var beltPixels, out var beltNormalPixels);
        texList.Add(new LaboratoryCharacterTexture(beltTexName, beltSize, beltSize, beltPixels));
        if (beltNormName != null)
            texList.Add(new LaboratoryCharacterTexture(beltNormName, beltSize, beltSize, beltNormalPixels));

        var skinTransfer = hasEmbeddedSkins && bodyJoints != null && bodyWeights != null
            ? new NearestBodySkinTransfer(bodyPositions, bodyJoints, bodyWeights)
            : null;

        // 1. Heavyweight white kimono jacket torso & skirt (left-over-right wrapped front)
        {
            var mb = new MeshBuilder();
            BuildJacketTorso(mb, profile);
            primitives.Add(mb.ToPrimitive(
                fabricTexName,
                colorFactor: new Vector3(0.96f, 0.955f, 0.94f),
                roughnessFactor: 0.84f,
                normalTexture: fabricNormName,
                normalScale: 0.85f,
                skinTransfer: skinTransfer));
        }

        // 2 & 3. Left & right 3/4 kimono sleeves as dedicated primitives so auto-skinning can blend them cleanly along the arm axis
        {
            var mb = new MeshBuilder();
            BuildSleeve(mb, profile, isLeft: true);
            primitives.Add(mb.ToPrimitive(
                fabricTexName,
                colorFactor: new Vector3(0.96f, 0.955f, 0.94f),
                roughnessFactor: 0.84f,
                normalTexture: fabricNormName,
                normalScale: 0.85f,
                skinTransfer: skinTransfer));
        }
        {
            var mb = new MeshBuilder();
            BuildSleeve(mb, profile, isLeft: false);
            primitives.Add(mb.ToPrimitive(
                fabricTexName,
                colorFactor: new Vector3(0.96f, 0.955f, 0.94f),
                roughnessFactor: 0.84f,
                normalTexture: fabricNormName,
                normalScale: 0.85f,
                skinTransfer: skinTransfer));
        }

        // 4. Thick multi-stitched kimono lapel collar (eri) wrapping left-over-right
        {
            var mb = new MeshBuilder();
            BuildLapelCollar(mb, profile);
            primitives.Add(mb.ToPrimitive(
                fabricTexName,
                colorFactor: new Vector3(0.98f, 0.975f, 0.96f),
                roughnessFactor: 0.82f,
                normalTexture: fabricNormName,
                normalScale: 1.0f,
                skinTransfer: skinTransfer));
        }

        // 5. Recessed charcoal-navy athletic undershirt inside the V-neck opening (covers deleted chest triangles cleanly)
        {
            var mb = new MeshBuilder();
            BuildInnerUndershirt(mb, profile);
            primitives.Add(mb.ToPrimitive(
                texture: null,
                colorFactor: new Vector3(0.14f, 0.16f, 0.20f),
                roughnessFactor: 0.88f,
                normalTexture: null,
                normalScale: 0.0f,
                skinTransfer: skinTransfer));
        }

        // 6. Loose white martial arts trousers (zubon) falling to just above the bare ankles
        {
            var mb = new MeshBuilder();
            BuildTrousers(mb, profile);
            primitives.Add(mb.ToPrimitive(
                fabricTexName,
                colorFactor: new Vector3(0.94f, 0.935f, 0.92f),
                roughnessFactor: 0.86f,
                normalTexture: fabricNormName,
                normalScale: 0.72f,
                skinTransfer: skinTransfer));
        }

        // 7. Black martial arts belt (obi), sculpted front square knot (koma-musubi), and hanging tails
        {
            var mb = new MeshBuilder();
            BuildBlackBelt(mb, profile);
            primitives.Add(mb.ToPrimitive(
                beltTexName,
                colorFactor: new Vector3(0.96f, 0.96f, 0.98f),
                roughnessFactor: 0.78f,
                normalTexture: beltNormName,
                normalScale: 0.95f,
                skinTransfer: skinTransfer));
        }

        return (primitives, texList.ToArray());
    }

    private static void BuildJacketTorso(MeshBuilder mb, BodyProfile p)
    {
        var s = p.Scale;
        const int rows = 30;
        const int cols = 44;

        var yBottom = 0.625f * s;
        var yTop = 1.462f * s;
        var yWaist = 0.990f * s;

        var ringIndices = new int[rows + 1][];
        for (var r = 0; r <= rows; r++)
        {
            var tv = (float)r / rows;
            var y = Lerp(yBottom, yTop, tv);
            p.SampleTorso(y, out var bodyRx, out var zFront, out var zBack);

            var zCenter = 0.5f * (zFront + zBack);
            var bodyRz = MathF.Max(0.065f * s, 0.5f * (zFront - zBack));

            // Waist cinch around Y = 0.99, loose upper chest ease, gently flaring gi skirt below the belt.
            var waistDist = MathF.Abs(y - yWaist) / (0.095f * s);
            var waistCinch = MathF.Exp(-waistDist * waistDist);

            var skirtT = Math.Clamp((yWaist - y) / (yWaist - yBottom), 0f, 1f);
            var upperT = Math.Clamp((y - yWaist) / (yTop - yWaist), 0f, 1f);

            var easeX = Lerp(0.018f, 0.024f, upperT) * s
                      + (skirtT * 0.032f + skirtT * skirtT * 0.024f) * s
                      - waistCinch * 0.008f * s;
            var easeZ = Lerp(0.018f, 0.022f, upperT) * s
                      + (skirtT * 0.036f + skirtT * skirtT * 0.026f) * s
                      - waistCinch * 0.006f * s;

            // Keep shoulder silhouette broad and clean up near Y = 1.38..1.46.
            var shoulderBoost = SmoothStep(1.26f * s, 1.40f * s, y) * (1f - SmoothStep(1.42f * s, 1.47f * s, y)) * 0.014f * s;
            var rx = bodyRx + easeX + shoulderBoost;
            var rz = bodyRz + easeZ;

            // Left-over-right kimono wrap angles (theta = 0 is front +Z, +PI/2 is left +X, -PI/2 is right -X, +/-PI is back -Z).
            // Sweep from inner tucked right-front edge -> right side -> back -> left side -> outer overlapping left-front edge.
            float thetaInner;
            float thetaOuter;
            if (y >= yWaist)
            {
                var u = (y - yWaist) / (yTop - yWaist); // 0 at waist .. 1 at neck
                // Outer (left) lapel crosses from left neck (+0.48 rad) down to right waist (-0.36 rad).
                thetaOuter = Lerp(-0.36f, 0.48f, MathF.Pow(u, 0.92f));
                // Inner (right) lapel crosses from right neck (-0.48 rad) down to tucked left waist (+0.26 rad).
                thetaInner = Lerp(0.26f, -0.48f, MathF.Pow(u, 0.92f));
            }
            else
            {
                // Below waist, the outer overlap continues cleanly down the front-right skirt.
                thetaOuter = Lerp(-0.36f, -0.28f, skirtT);
                thetaInner = Lerp(0.26f, 0.22f, skirtT);
            }

            // Convert sweep so theta decreases monotonically from thetaInner (front) -> -PI/2 (right) -> -PI (back) -> -3PI/2 (left) -> thetaOuter - 2PI (front overlap).
            var thetaStart = thetaInner;
            var thetaEnd = thetaOuter - MathF.Tau;

            var rowVerts = new int[cols + 1];
            for (var c = 0; c <= cols; c++)
            {
                var tu = (float)c / cols;
                var theta = Lerp(thetaStart, thetaEnd, tu);
                var sinT = MathF.Sin(theta);
                var cosT = MathF.Cos(theta);

                // Subtle organic cloth drape folds: strongest on the skirt below the belt and near the waist gathers.
                var foldAmp = (0.0045f * skirtT + 0.0022f * waistCinch) * s;
                var fold = foldAmp * (0.60f * MathF.Sin(theta * 7f + tv * 1.4f) + 0.40f * MathF.Cos(theta * 11f - tv * 2.0f));

                // Layer offset so the outer left panel cleanly overlaps in front of the inner right panel.
                var innerFade = 1f - SmoothStep(0.0f, 0.14f, tu);
                var outerFade = SmoothStep(0.84f, 1.0f, tu);
                var layerOffset = (-0.005f * innerFade + 0.009f * outerFade) * s;

                // Gently square off torso sides/chest so it looks like tailored heavyweight cotton, not a balloon.
                var superR = 1f + 0.05f * (sinT * sinT * cosT * cosT);
                var localRx = (rx + fold + layerOffset) * superR;
                var localRz = (rz + fold + layerOffset) * superR;

                var x = sinT * localRx;
                var z = zCenter + cosT * localRz;

                // At the very top neck ring (tv > 0.92), tuck smoothly inward toward the neck base.
                if (tv > 0.92f)
                {
                    var neckT = (tv - 0.92f) / 0.08f;
                    var neckX = sinT * (p.NeckRx + 0.010f * s);
                    var neckZ = p.NeckZCenter + cosT * (p.NeckRz + 0.010f * s);
                    // Only pull in near the front/back neck; keep outer shoulder bridge intact.
                    var neckMask = MathF.Pow(MathF.Abs(cosT), 1.4f);
                    x = Lerp(x, neckX, neckT * neckMask * 0.65f);
                    z = Lerp(z, neckZ, neckT * neckMask * 0.65f);
                }

                // UV mapped to the main white woven cotton region (u in [0.03, 0.72], v in [0.04, 0.96]).
                var uTex = Lerp(0.03f, 0.72f, tu);
                var vTex = Lerp(0.96f, 0.04f, tv);
                rowVerts[c] = mb.AddVertex(new Vector3(x, y, z), Vector3.UnitZ, new Vector2(uTex, vTex));
            }

            ringIndices[r] = rowVerts;
        }

        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var a = ringIndices[r][c];
                var b = ringIndices[r][c + 1];
                var d = ringIndices[r + 1][c];
                var e = ringIndices[r + 1][c + 1];
                mb.AddQuad(a, d, e, b);
            }
        }

        // Turned-in bottom hem return lip for realistic heavyweight cloth thickness at Y = yBottom.
        var bottomReturn = new int[cols + 1];
        for (var c = 0; c <= cols; c++)
        {
            var outer = mb.Positions[ringIndices[0][c]];
            var center = new Vector3(0f, outer.Y, p.TorsoCenterZ(yBottom));
            var toCenter = Vector3.Normalize(center - outer);
            var innerPos = outer + toCenter * (0.012f * s) + new Vector3(0f, 0.018f * s, 0f);
            bottomReturn[c] = mb.AddVertex(innerPos, -Vector3.UnitY, new Vector2(Lerp(0.03f, 0.72f, (float)c / cols), 0.97f));
        }
        for (var c = 0; c < cols; c++)
            mb.AddQuad(ringIndices[0][c], ringIndices[0][c + 1], bottomReturn[c + 1], bottomReturn[c]);

        // Add subtle rounded shoulder cap bridges between the neck collar and outer shoulder/armholes.
        BuildShoulderBridge(mb, p, isLeft: true);
        BuildShoulderBridge(mb, p, isLeft: false);

        mb.ComputeSmoothNormals();
    }

    private static void BuildShoulderBridge(MeshBuilder mb, BodyProfile p, bool isLeft)
    {
        var s = p.Scale;
        var sign = isLeft ? 1f : -1f;
        const int stepsX = 6;
        const int stepsArc = 10;

        var grid = new int[stepsX + 1][];
        for (var ix = 0; ix <= stepsX; ix++)
        {
            var tx = (float)ix / stepsX;
            var topY = Lerp(1.474f * s, 1.404f * s, MathF.Pow(tx, 1.15f));
            var halfDepth = Lerp(0.088f * s, 0.092f * s, tx);
            var zCenter = Lerp(p.NeckZCenter - 0.010f * s, 0.018f * s, tx);

            grid[ix] = new int[stepsArc + 1];
            for (var ia = 0; ia <= stepsArc; ia++)
            {
                var ta = (float)ia / stepsArc; // 0 = front, 0.5 = top crest, 1 = back
                // Keep the front collar edge cleanly behind the lapel (xAbs >= 0.082) while sealing the back trapezius down to 0.055.
                var xInner = Lerp(0.084f, 0.055f, SmoothStep(0.25f, 0.65f, ta)) * s;
                var xAbs = Lerp(xInner, 0.222f * s, tx);
                var angle = Lerp(0.06f, MathF.PI - 0.02f, ta);
                var y = topY - (1f - MathF.Sin(angle)) * (0.066f * s);
                var z = zCenter + MathF.Cos(angle) * halfDepth;
                var u = Lerp(0.20f, 0.45f, tx);
                var v = Lerp(0.05f, 0.20f, ta);
                grid[ix][ia] = mb.AddVertex(new Vector3(sign * xAbs, y, z), Vector3.UnitY, new Vector2(u, v));
            }
        }

        for (var ix = 0; ix < stepsX; ix++)
        for (var ia = 0; ia < stepsArc; ia++)
        {
            if (isLeft)
                mb.AddQuad(grid[ix][ia], grid[ix + 1][ia], grid[ix + 1][ia + 1], grid[ix][ia + 1]);
            else
                mb.AddQuad(grid[ix][ia], grid[ix][ia + 1], grid[ix + 1][ia + 1], grid[ix + 1][ia]);
        }
    }

    private static void BuildLapelCollar(MeshBuilder mb, BodyProfile p)
    {
        var s = p.Scale;
        var yWaist = 0.985f * s;
        var yNeck = 1.468f * s;

        // Build two continuous stitched collar bands:
        // 1) Inner (right-side) lapel running from back-neck -> right neck -> down across chest to left waist
        // 2) Outer (left-side) lapel running from back-neck -> left neck -> down across chest OVER the inner lapel to right waist
        BuildLapelRibbon(mb, p, isOuterLeftLapel: false, yWaist, yNeck);
        BuildLapelRibbon(mb, p, isOuterLeftLapel: true, yWaist, yNeck);
        mb.ComputeSmoothNormals();
    }

    private static void BuildLapelRibbon(MeshBuilder mb, BodyProfile p, bool isOuterLeftLapel, float yWaist, float yNeck)
    {
        var s = p.Scale;
        const int segs = 28;
        const int profilePts = 6; // thick rounded rectangular cross-section

        var width = 0.044f * s;
        var thickness = 0.011f * s;
        var rings = new int[segs + 1][];

        // Compute centerline points along the collar path:
        // t in [0..0.28]: back of neck around to side of neck
        // t in [0.28..1.00]: side of neck diagonally down across chest into the belt at the waist
        var centers = new Vector3[segs + 1];
        var normals = new Vector3[segs + 1];

        for (var i = 0; i <= segs; i++)
        {
            var t = (float)i / segs;
            float y;
            float theta;
            float radialBoost;

            if (t < 0.28f)
            {
                var u = t / 0.28f;
                y = Lerp(yNeck + 0.010f * s, yNeck - 0.005f * s, u);
                // Sweep from back center (+/-PI) around side of neck to front-side (+/-0.48 rad)
                var targetTheta = isOuterLeftLapel ? 0.50f : -0.50f;
                var startTheta = isOuterLeftLapel ? MathF.PI : -MathF.PI;
                theta = Lerp(startTheta, targetTheta, u);
                radialBoost = 0.004f * s;
            }
            else
            {
                var u = (t - 0.28f) / 0.72f; // 0 at neck .. 1 at waist
                y = Lerp(yNeck - 0.005f * s, yWaist, u);
                if (isOuterLeftLapel)
                {
                    theta = Lerp(0.50f, -0.37f, MathF.Pow(u, 0.94f));
                    // Ride clearly in front of the inner lapel across the chest crossover.
                    radialBoost = (0.014f + 0.005f * MathF.Sin(u * MathF.PI)) * s;
                }
                else
                {
                    theta = Lerp(-0.50f, 0.26f, MathF.Pow(u, 0.94f));
                    radialBoost = 0.004f * s;
                }
            }

            p.SampleTorso(y, out var bodyRx, out var zFront, out var zBack);
            var zCenter = 0.5f * (zFront + zBack);
            var bodyRz = MathF.Max(0.065f * s, 0.5f * (zFront - zBack));

            var waistDist = MathF.Abs(y - yWaist) / (0.095f * s);
            var waistCinch = MathF.Exp(-waistDist * waistDist);
            var upperT = Math.Clamp((y - yWaist) / (yNeck - yWaist), 0f, 1f);

            var rx = bodyRx + Lerp(0.018f, 0.025f, upperT) * s - waistCinch * 0.008f * s + radialBoost;
            var rz = bodyRz + Lerp(0.017f, 0.022f, upperT) * s - waistCinch * 0.006f * s + radialBoost;

            // Blend to tighter neck radius at the top neck curve.
            if (t < 0.34f)
            {
                var neckBlend = 1f - SmoothStep(0.18f, 0.34f, t);
                rx = Lerp(rx, p.NeckRx + 0.016f * s, neckBlend);
                rz = Lerp(rz, p.NeckRz + 0.016f * s, neckBlend);
                zCenter = Lerp(zCenter, p.NeckZCenter, neckBlend);
            }

            var sinT = MathF.Sin(theta);
            var cosT = MathF.Cos(theta);
            var superR = 1f + 0.04f * (sinT * sinT * cosT * cosT);

            centers[i] = new Vector3(sinT * rx * superR, y, zCenter + cosT * rz * superR);
            normals[i] = Vector3.Normalize(new Vector3(sinT / MathF.Max(rx, 0.01f), 0.12f * (1f - t), cosT / MathF.Max(rz, 0.01f)));
        }

        // Cross-section profile offsets (b = across lapel width, n = outward thickness).
        ReadOnlySpan<(float B, float N, float UFrac)> profile =
        [
            (-0.50f, -0.35f, 0.00f),
            (-0.50f,  0.45f, 0.12f),
            (-0.18f,  0.60f, 0.36f),
            ( 0.18f,  0.60f, 0.64f),
            ( 0.50f,  0.45f, 0.88f),
            ( 0.50f, -0.35f, 1.00f)
        ];

        for (var i = 0; i <= segs; i++)
        {
            var tangent = i == 0
                ? Vector3.Normalize(centers[1] - centers[0])
                : i == segs
                    ? Vector3.Normalize(centers[segs] - centers[segs - 1])
                    : Vector3.Normalize(centers[i + 1] - centers[i - 1]);

            var outN = normals[i];
            var side = Vector3.Normalize(Vector3.Cross(outN, tangent));
            if (side.LengthSquared() < 1e-4f)
                side = Vector3.UnitX;
            outN = Vector3.Normalize(Vector3.Cross(tangent, side));

            rings[i] = new int[profilePts];
            var vTex = Lerp(0.04f, 0.96f, (float)i / segs);
            for (var k = 0; k < profilePts; k++)
            {
                var pos = centers[i] + side * (profile[k].B * width) + outN * (profile[k].N * thickness);
                // Map strictly into the right-hand stitched lapel strip u in [0.79, 0.97].
                var uTex = Lerp(0.79f, 0.97f, profile[k].UFrac);
                rings[i][k] = mb.AddVertex(pos, outN, new Vector2(uTex, vTex));
            }
        }

        for (var i = 0; i < segs; i++)
        {
            for (var k = 0; k < profilePts; k++)
            {
                var kn = (k + 1) % profilePts;
                mb.AddQuad(rings[i][k], rings[i + 1][k], rings[i + 1][kn], rings[i][kn]);
            }
        }
    }

    private static void BuildInnerUndershirt(MeshBuilder mb, BodyProfile p)
    {
        var s = p.Scale;
        const int rows = 8;
        const int cols = 16;

        // Snug inner athletic crew-neck chest backing from Y = 1.24 up to Y = 1.430 (just overlapping the intact neck skin at Y >= 1.40).
        var yMin = 1.24f * s;
        var yMax = 1.432f * s;
        var grid = new int[rows + 1][];

        for (var r = 0; r <= rows; r++)
        {
            var tv = (float)r / rows;
            var y = Lerp(yMin, yMax, tv);
            p.SampleTorso(y, out var bodyRx, out var zFront, out var zBack);
            var zCenter = 0.5f * (zFront + zBack);
            var bodyRz = MathF.Max(0.06f * s, 0.5f * (zFront - zBack));

            // Slight crew-neck dip at the center front of the top edge.
            grid[r] = new int[cols + 1];
            for (var c = 0; c <= cols; c++)
            {
                var tu = (float)c / cols;
                var theta = Lerp(-0.95f, 0.95f, tu);
                var crewDip = tv * tv * 0.016f * s * MathF.Cos(theta * 1.4f);
                var localY = y - crewDip;

                var rx = Lerp(bodyRx + 0.006f * s, p.NeckRx + 0.006f * s, MathF.Pow(tv, 1.8f));
                var rz = Lerp(bodyRz + 0.006f * s, p.NeckRz + 0.010f * s, MathF.Pow(tv, 1.8f));
                var zc = Lerp(zCenter, p.NeckZCenter, MathF.Pow(tv, 1.8f));

                var x = MathF.Sin(theta) * rx;
                var z = zc + MathF.Cos(theta) * rz;
                grid[r][c] = mb.AddVertex(new Vector3(x, localY, z), Vector3.UnitZ, new Vector2(tu, tv));
            }
        }

        for (var r = 0; r < rows; r++)
        for (var c = 0; c < cols; c++)
            mb.AddQuad(grid[r][c], grid[r][c + 1], grid[r + 1][c + 1], grid[r + 1][c]);

        mb.ComputeSmoothNormals();
    }

    private static void BuildSleeve(MeshBuilder mb, BodyProfile p, bool isLeft)
    {
        var s = p.Scale;
        var sign = isLeft ? 1f : -1f;
        const int rings = 14;
        const int segs = 24;

        // 3/4 karate/judo sleeve: starts tucked into the shoulder seam (|x| = 0.165) and ends mid-forearm (|x| = 0.375),
        // covering 100% of deleted shoulder/upper-arm faces (|x| <= 0.26) while leaving bare forearms & hands visible.
        var xStart = 0.165f * s;
        var xEnd = 0.375f * s;

        var centers = new Vector3[rings + 1];
        var radY = new float[rings + 1];
        var radZ = new float[rings + 1];

        for (var r = 0; r <= rings; r++)
        {
            var t = (float)r / rings;
            var xAbs = Lerp(xStart, xEnd, t);
            p.SampleArm(xAbs, isLeft, out var armY, out var armZ, out var armRy, out var armRz);

            // Tailored athletic martial-arts gi sleeve: relaxed drape without ballooning over the shoulder.
            var looseness = Lerp(0.022f, 0.024f, t) * s;
            var hangDrop = Lerp(0.010f, 0.010f, t) * s;
            centers[r] = new Vector3(sign * xAbs, armY - hangDrop * 0.40f, armZ);
            radY[r] = MathF.Max(armRy + looseness, Lerp(0.086f, 0.072f, t) * s);
            radZ[r] = MathF.Max(armRz + looseness * 0.85f, Lerp(0.080f, 0.066f, t) * s);
        }

        var grid = new int[rings + 1][];
        for (var r = 0; r <= rings; r++)
        {
            var t = (float)r / rings;
            var axis = r == 0
                ? Vector3.Normalize(centers[1] - centers[0])
                : r == rings
                    ? Vector3.Normalize(centers[rings] - centers[rings - 1])
                    : Vector3.Normalize(centers[r + 1] - centers[r - 1]);

            // Build orthonormal frame (up, fwd) perpendicular to arm axis.
            var fwd = Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitY) * (isLeft ? -1f : 1f));
            if (fwd.LengthSquared() < 1e-4f)
                fwd = Vector3.UnitZ;
            var up = Vector3.Normalize(Vector3.Cross(fwd, axis) * (isLeft ? -1f : 1f));
            if (up.Y < 0f)
                up = -up;
            fwd = Vector3.Normalize(Vector3.Cross(axis, up) * (isLeft ? 1f : -1f));

            grid[r] = new int[segs + 1];
            for (var c = 0; c <= segs; c++)
            {
                var u = (float)c / segs;
                var phi = u * MathF.Tau;
                var cosP = MathF.Cos(phi);
                var sinP = MathF.Sin(phi);

                // Slightly droop the bottom of the sleeve (sinP < 0) like loose hanging gi cotton.
                var droop = sinP < 0f ? (-sinP * 0.015f * s) : 0f;
                var fold = 0.0025f * s * MathF.Sin(phi * 5f + t * 2.5f);
                var offset = fwd * (cosP * (radZ[r] + fold)) + up * (sinP * (radY[r] + fold) - droop);
                var pos = centers[r] + offset;

                var uTex = Lerp(0.05f, 0.70f, u);
                var vTex = Lerp(0.06f, 0.48f, t);
                grid[r][c] = mb.AddVertex(pos, Vector3.Normalize(offset), new Vector2(uTex, vTex));
            }
        }

        for (var r = 0; r < rings; r++)
        {
            for (var c = 0; c < segs; c++)
            {
                if (isLeft)
                    mb.AddQuad(grid[r][c], grid[r + 1][c], grid[r + 1][c + 1], grid[r][c + 1]);
                else
                    mb.AddQuad(grid[r][c], grid[r][c + 1], grid[r + 1][c + 1], grid[r + 1][c]);
            }
        }

        // Turned-in inner sleeve cuff return wall so looking up the sleeve shows solid folded fabric.
        var cuffOuter = grid[rings];
        var cuffInner = new int[segs + 1];
        var endAxis = Vector3.Normalize(centers[rings] - centers[rings - 1]);
        for (var c = 0; c <= segs; c++)
        {
            var posOuter = mb.Positions[cuffOuter[c]];
            var radial = posOuter - centers[rings];
            var innerPos = centers[rings] - endAxis * (0.028f * s) + radial * 0.84f;
            cuffInner[c] = mb.AddVertex(innerPos, -Vector3.Normalize(radial), new Vector2(Lerp(0.05f, 0.70f, (float)c / segs), 0.49f));
        }
        for (var c = 0; c < segs; c++)
        {
            if (isLeft)
                mb.AddQuad(cuffOuter[c], cuffInner[c], cuffInner[c + 1], cuffOuter[c + 1]);
            else
                mb.AddQuad(cuffOuter[c], cuffOuter[c + 1], cuffInner[c + 1], cuffInner[c]);
        }

        mb.ComputeSmoothNormals();
    }

    private static void BuildTrousers(MeshBuilder mb, BodyProfile p)
    {
        var s = p.Scale;

        // 1. Upper pelvis/hip trouser seat hidden neatly under the jacket skirt (Y = 0.74 .. 0.97).
        {
            const int rows = 6;
            const int cols = 28;
            var y0 = 0.755f * s;
            var y1 = 0.975f * s;
            var grid = new int[rows + 1][];
            for (var r = 0; r <= rows; r++)
            {
                var tv = (float)r / rows;
                var y = Lerp(y0, y1, tv);
                p.SampleTorso(y, out var bodyRx, out var zFront, out var zBack);
                var zc = 0.5f * (zFront + zBack);
                var rz = MathF.Max(0.09f * s, 0.5f * (zFront - zBack)) + 0.014f * s;
                var rx = bodyRx + 0.012f * s;

                grid[r] = new int[cols + 1];
                for (var c = 0; c <= cols; c++)
                {
                    var tu = (float)c / cols;
                    var phi = tu * MathF.Tau;
                    var pos = new Vector3(MathF.Sin(phi) * rx, y, zc + MathF.Cos(phi) * rz);
                    grid[r][c] = mb.AddVertex(pos, Vector3.UnitZ, new Vector2(Lerp(0.04f, 0.70f, tu), Lerp(0.55f, 0.70f, tv)));
                }
            }
            for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
                mb.AddQuad(grid[r][c], grid[r][c + 1], grid[r + 1][c + 1], grid[r + 1][c]);
        }

        // 2. Left & right loose martial arts trouser legs from crotch/upper thigh down to ankle hem (Y = 0.145).
        BuildTrouserLeg(mb, p, isLeft: true);
        BuildTrouserLeg(mb, p, isLeft: false);

        mb.ComputeSmoothNormals();
    }

    private static void BuildTrouserLeg(MeshBuilder mb, BodyProfile p, bool isLeft)
    {
        var s = p.Scale;
        var sign = isLeft ? 1f : -1f;
        const int rows = 20;
        const int cols = 24;

        var yBottom = 0.145f * s; // Just above bare ankle (deleted leg faces end at Y = 0.309)
        var yTop = 0.820f * s;

        var grid = new int[rows + 1][];
        for (var r = 0; r <= rows; r++)
        {
            var tv = (float)r / rows;
            var y = Lerp(yBottom, yTop, tv);
            p.SampleLeg(y, isLeft, out var cx, out var cz, out var bodyRx, out var bodyRz);

            // Loose karate/judo gi trouser ease: wide athletic drape from knee to ankle,
            // tucked cleanly inside the overlapping gi jacket skirt above Y = 0.64.
            var skirtTuck = SmoothStep(0.60f * s, 0.78f * s, y);
            var ease = Lerp(0.030f, 0.012f, skirtTuck) * s;
            var rx = MathF.Max(bodyRx + ease, Lerp(0.070f, 0.094f, tv) * s);
            var rz = MathF.Max(bodyRz + ease, Lerp(0.074f, 0.098f, tv) * s);

            grid[r] = new int[cols + 1];
            for (var c = 0; c <= cols; c++)
            {
                var tu = (float)c / cols;
                var phi = tu * MathF.Tau;
                var sinP = MathF.Sin(phi);
                var cosP = MathF.Cos(phi);

                // Subtle vertical trouser drape creases.
                var crease = 0.0035f * s * (1f - 0.5f * tv) * MathF.Sin(phi * 6f + tv * 1.2f);
                var x = cx + sinP * (rx + crease);
                var z = cz + cosP * (rz + crease);

                // Prevent left and right trouser legs from overlapping across the midline X = 0.
                var minMidClearance = 0.006f * s;
                if (isLeft && x < minMidClearance)
                    x = minMidClearance;
                else if (!isLeft && x > -minMidClearance)
                    x = -minMidClearance;

                var uTex = Lerp(0.04f, 0.70f, tu);
                var vTex = Lerp(0.96f, 0.54f, tv);
                grid[r][c] = mb.AddVertex(new Vector3(x, y, z), Vector3.UnitZ, new Vector2(uTex, vTex));
            }
        }

        for (var r = 0; r < rows; r++)
        for (var c = 0; c < cols; c++)
            mb.AddQuad(grid[r][c], grid[r][c + 1], grid[r + 1][c + 1], grid[r + 1][c]);

        // Turned-in ankle cuff thickness wall so looking from below never shows hollow paper edges.
        p.SampleLeg(yBottom, isLeft, out var footCx, out var footCz, out _, out _);
        var cuffOuter = grid[0];
        var cuffInner = new int[cols + 1];
        for (var c = 0; c <= cols; c++)
        {
            var outer = mb.Positions[cuffOuter[c]];
            var center = new Vector3(footCx, yBottom, footCz);
            var innerPos = center + (outer - center) * 0.80f + new Vector3(0f, 0.024f * s, 0f);
            cuffInner[c] = mb.AddVertex(innerPos, -Vector3.UnitY, new Vector2(Lerp(0.04f, 0.70f, (float)c / cols), 0.97f));
        }
        for (var c = 0; c < cols; c++)
            mb.AddQuad(cuffOuter[c], cuffInner[c], cuffInner[c + 1], cuffOuter[c + 1]);
    }

    private static void BuildBlackBelt(MeshBuilder mb, BodyProfile p)
    {
        var s = p.Scale;
        var yWaist = 0.990f * s;
        var beltHalfH = 0.027f * s;
        var beltThick = 0.012f * s;

        p.SampleTorso(yWaist, out var bodyRx, out var zFront, out var zBack);
        var zCenter = 0.5f * (zFront + zBack);
        var bodyRz = MathF.Max(0.075f * s, 0.5f * (zFront - zBack));

        // Belt wraps cleanly outside the cinched jacket waist (jacket at waist has ~0.010..0.019 ease + 0.009 front overlap).
        var wrapRx = bodyRx + 0.022f * s;
        var wrapRz = bodyRz + 0.024f * s;

        // 1. Wrapped Obi Waistband with beveled top/bottom edges.
        const int segs = 40;
        ReadOnlySpan<(float YFrac, float RFrac, float VTex)> beltProfile =
        [
            (-1.00f, 0.00f, 0.04f),
            (-1.00f, 0.78f, 0.14f),
            (-0.72f, 1.00f, 0.25f),
            ( 0.72f, 1.00f, 0.75f),
            ( 1.00f, 0.78f, 0.86f),
            ( 1.00f, 0.00f, 0.96f)
        ];

        var rings = new int[segs + 1][];
        for (var i = 0; i <= segs; i++)
        {
            var tu = (float)i / segs;
            var theta = tu * MathF.Tau;
            var sinT = MathF.Sin(theta);
            var cosT = MathF.Cos(theta);
            var superR = 1f + 0.04f * (sinT * sinT * cosT * cosT);

            // Slight extra clearance right in front where the left jacket lapel overlaps.
            var frontBulge = MathF.Max(0f, cosT) * 0.006f * s;

            rings[i] = new int[beltProfile.Length];
            var uTex = Lerp(0.03f, 0.78f, tu); // Main stitched belt section (without tip stripe)
            for (var k = 0; k < beltProfile.Length; k++)
            {
                var rAdd = beltProfile[k].RFrac * beltThick + frontBulge;
                var x = sinT * (wrapRx + rAdd) * superR;
                var y = yWaist + beltProfile[k].YFrac * beltHalfH;
                var z = zCenter + cosT * (wrapRz + rAdd) * superR;
                rings[i][k] = mb.AddVertex(new Vector3(x, y, z), Vector3.Normalize(new Vector3(sinT, 0f, cosT)), new Vector2(uTex, beltProfile[k].VTex));
            }
        }

        for (var i = 0; i < segs; i++)
        {
            for (var k = 0; k < beltProfile.Length; k++)
            {
                var kn = (k + 1) % beltProfile.Length;
                mb.AddQuad(rings[i][k], rings[i + 1][k], rings[i + 1][kn], rings[i][kn]);
            }
        }

        // 2. Sculpted Front Square Knot (koma-musubi) right at center front.
        var frontZ = zCenter + wrapRz + beltThick + 0.006f * s;
        BuildBeltKnot(mb, new Vector3(0f, yWaist, frontZ + 0.008f * s), s);

        // 3. Two Hanging Belt Tails draping in front of the white kimono skirt.
        BuildBeltTail(mb, p, isLeft: true, yWaist, frontZ, length: 0.315f * s);
        BuildBeltTail(mb, p, isLeft: false, yWaist, frontZ, length: 0.345f * s);

        mb.ComputeSmoothNormals();
    }

    private static void BuildBeltKnot(MeshBuilder mb, Vector3 center, float s)
    {
        // Pillowed superellipsoid martial arts square knot with a pinched center waist.
        const int uSegs = 16;
        const int vSegs = 12;
        var rx = 0.036f * s;
        var ry = 0.032f * s;
        var rz = 0.020f * s;

        var grid = new int[vSegs + 1][];
        for (var iv = 0; iv <= vSegs; iv++)
        {
            var tv = (float)iv / vSegs;
            var lat = Lerp(-MathF.PI * 0.48f, MathF.PI * 0.48f, tv);
            var cosLat = MathF.Cos(lat);
            var sinLat = MathF.Sin(lat);

            grid[iv] = new int[uSegs + 1];
            for (var iu = 0; iu <= uSegs; iu++)
            {
                var tu = (float)iu / uSegs;
                var lon = tu * MathF.Tau;
                var cosLon = MathF.Cos(lon);
                var sinLon = MathF.Sin(lon);

                // Rounded-square knot profile (superellipse exponent 0.65) + subtle diagonal wrap crease.
                static float SignedPow(float v, float e) => MathF.CopySign(MathF.Pow(MathF.Abs(v), e), v);
                var nx = SignedPow(cosLat * sinLon, 0.70f);
                var ny = SignedPow(sinLat, 0.72f);
                var nz = SignedPow(cosLat * cosLon, 0.70f);

                var crease = 1f - 0.08f * MathF.Exp(-MathF.Pow((nx - ny * 0.5f) * 3.5f, 2f));
                var pos = center + new Vector3(nx * rx * crease, ny * ry * crease, nz * rz * crease);
                grid[iv][iu] = mb.AddVertex(pos, Vector3.Normalize(new Vector3(nx, ny, nz)), new Vector2(Lerp(0.10f, 0.65f, tu), Lerp(0.12f, 0.88f, tv)));
            }
        }

        for (var iv = 0; iv < vSegs; iv++)
        for (var iu = 0; iu < uSegs; iu++)
            mb.AddQuad(grid[iv][iu], grid[iv][iu + 1], grid[iv + 1][iu + 1], grid[iv + 1][iu]);
    }

    private static void BuildBeltTail(MeshBuilder mb, BodyProfile p, bool isLeft, float yWaist, float knotFrontZ, float length)
    {
        var s = p.Scale;
        var sign = isLeft ? 1f : -1f;
        const int segs = 14;

        var width = 0.046f * s;
        var thick = 0.008f * s;

        var centers = new Vector3[segs + 1];
        for (var i = 0; i <= segs; i++)
        {
            var t = (float)i / segs;
            var y = yWaist - 0.012f * s - t * length;

            // Compute exact jacket skirt front Z at this height so the hanging tail ALWAYS floats cleanly in front of the skirt!
            p.SampleTorso(y, out var bodyRx, out var zFront, out var zBack);
            var zCenter = 0.5f * (zFront + zBack);
            var bodyRz = MathF.Max(0.065f * s, 0.5f * (zFront - zBack));
            var skirtT = Math.Clamp((yWaist - y) / (yWaist - 0.625f * s), 0f, 1f);
            var jacketRz = bodyRz + 0.018f * s + (skirtT * 0.036f + skirtT * skirtT * 0.026f) * s + 0.010f * s;

            // Smooth S-curve outward splay from the knot.
            var x = sign * (0.024f + 0.072f * MathF.Pow(t, 0.82f)) * s;
            var thetaApprox = x / MathF.Max(bodyRx + 0.03f * s, 0.05f);
            var skirtSurfaceZ = zCenter + MathF.Cos(Math.Clamp(thetaApprox, -1.2f, 1.2f)) * jacketRz;

            var knotLift = (1f - SmoothStep(0f, 0.35f, t)) * MathF.Max(0f, knotFrontZ - skirtSurfaceZ);
            var flutter = MathF.Sin(t * MathF.PI) * 0.010f * s;
            var z = skirtSurfaceZ + 0.013f * s + knotLift + flutter;

            centers[i] = new Vector3(x, y, z);
        }

        // Cross-section of flat thick stitched belt ribbon (6 points around perimeter).
        ReadOnlySpan<(float W, float D, float VTex)> profile =
        [
            (-0.50f, -0.50f, 0.05f),
            (-0.50f,  0.50f, 0.14f),
            ( 0.00f,  0.55f, 0.50f),
            ( 0.50f,  0.50f, 0.86f),
            ( 0.50f, -0.50f, 0.95f),
            ( 0.00f, -0.55f, 0.50f)
        ];

        var rings = new int[segs + 1][];
        for (var i = 0; i <= segs; i++)
        {
            var t = (float)i / segs;
            var tangent = i == 0
                ? Vector3.Normalize(centers[1] - centers[0])
                : i == segs
                    ? Vector3.Normalize(centers[segs] - centers[segs - 1])
                    : Vector3.Normalize(centers[i + 1] - centers[i - 1]);

            // Slight natural twist along the hanging tail.
            var twist = sign * (0.14f * t);
            var forward = Vector3.Normalize(new Vector3(MathF.Sin(twist), 0f, MathF.Cos(twist)));
            var side = Vector3.Normalize(Vector3.Cross(forward, tangent));
            var outN = Vector3.Normalize(Vector3.Cross(tangent, side));

            // Right tail maps into u in [0.10, 0.97] so it picks up the subtle crimson-gold dan stripe near its tip!
            var uTex = isLeft ? Lerp(0.05f, 0.76f, t) : Lerp(0.10f, 0.97f, t);
            rings[i] = new int[profile.Length];
            for (var k = 0; k < profile.Length; k++)
            {
                var pos = centers[i] + side * (profile[k].W * width) + outN * (profile[k].D * thick);
                rings[i][k] = mb.AddVertex(pos, outN, new Vector2(uTex, profile[k].VTex));
            }
        }

        for (var i = 0; i < segs; i++)
        {
            for (var k = 0; k < profile.Length; k++)
            {
                var kn = (k + 1) % profile.Length;
                mb.AddQuad(rings[i][k], rings[i + 1][k], rings[i + 1][kn], rings[i][kn]);
            }
        }

        // Cap the bottom tip of the belt tail cleanly.
        var endRing = rings[segs];
        mb.AddQuad(endRing[0], endRing[1], endRing[3], endRing[4]);
    }

    private static void CreateKimonoFabricTextures(int size, out byte[] albedo, out byte[] normal)
    {
        albedo = new byte[size * size * 4];
        normal = new byte[size * size * 4];
        var height = new float[size * size];

        for (var y = 0; y < size; y++)
        {
            var v = (float)y / size;
            for (var x = 0; x < size; x++)
            {
                var u = (float)x / size;
                float h;
                float shade;

                if (u >= 0.76f)
                {
                    // Lapel collar strip (u in [0.76, 1.0]): heavyweight cotton with 5 crisp vertical stitching tracks!
                    var lu = (u - 0.76f) / 0.24f;
                    var weave = 0.22f * MathF.Sin(u * 260f * MathF.Tau) * MathF.Sin(v * 260f * MathF.Tau);

                    // 5 evenly spaced parallel stitched rows along the lapel.
                    var stitchGroove = 0f;
                    for (var row = 0; row < 5; row++)
                    {
                        var rowCenter = 0.14f + row * 0.18f;
                        var dist = MathF.Abs(lu - rowCenter);
                        if (dist < 0.028f)
                        {
                            var dash = 0.5f + 0.5f * MathF.Sin(v * 110f * MathF.Tau);
                            var profile = MathF.Cos((dist / 0.028f) * MathF.PI * 0.5f);
                            stitchGroove = MathF.Max(stitchGroove, profile * (0.45f + 0.55f * dash));
                        }
                    }

                    // Soft edge shading on lapel outer edges
                    var edgeShade = 1f - 0.07f * MathF.Pow(MathF.Abs(lu - 0.5f) * 2f, 3f);
                    h = 0.55f + weave * 0.18f - stitchGroove * 0.45f;
                    shade = edgeShade * (0.97f - stitchGroove * 0.08f + weave * 0.02f);
                }
                else
                {
                    // Main gi fabric (u in [0.0, 0.76]):
                    // Upper half (v < 0.52): classic judo/karate sashiko (rice-grain weave)
                    // Lower half (v >= 0.52): heavy cotton canvas twill + double-stitched hem border near v = 0.94..0.97
                    var isSashiko = v < 0.52f;
                    if (isSashiko)
                    {
                        var gx = u * 165f;
                        var gy = v * 130f;
                        var rowShift = ((int)MathF.Floor(gy) & 1) * 0.5f;
                        var fx = (gx + rowShift) - MathF.Floor(gx + rowShift) - 0.5f;
                        var fy = gy - MathF.Floor(gy) - 0.5f;
                        var grain = MathF.Exp(-(fx * fx * 18f + fy * fy * 8f));
                        var fineWeave = 0.5f + 0.5f * MathF.Sin(u * 290f * MathF.Tau) * MathF.Sin(v * 290f * MathF.Tau);
                        h = 0.35f + 0.45f * grain + 0.12f * fineWeave;
                        shade = 0.945f + 0.045f * grain + 0.015f * fineWeave;
                    }
                    else
                    {
                        var twill = 0.5f + 0.5f * MathF.Sin((u * 210f + v * 210f) * MathF.Tau);
                        var cross = 0.5f + 0.5f * MathF.Sin((u * 210f - v * 210f) * MathF.Tau);
                        var cloth = 0.65f * twill + 0.35f * cross;
                        h = 0.45f + 0.18f * cloth;
                        shade = 0.955f + 0.028f * cloth;

                        // Subtle horizontal double-stitched hem near bottom edge (v ~ 0.945 & 0.962).
                        var hemDist = MathF.Min(MathF.Abs(v - 0.942f), MathF.Abs(v - 0.958f));
                        if (hemDist < 0.0045f)
                        {
                            var dash = 0.5f + 0.5f * MathF.Sin(u * 140f * MathF.Tau);
                            var groove = MathF.Cos((hemDist / 0.0045f) * MathF.PI * 0.5f) * (0.4f + 0.6f * dash);
                            h -= groove * 0.32f;
                            shade -= groove * 0.055f;
                        }
                    }

                    // Very subtle organic cloth variation so large white surfaces feel alive and woven.
                    var broadFold = 0.014f * MathF.Sin(u * 9f * MathF.Tau + v * 3f) * MathF.Cos(v * 5f * MathF.Tau);
                    h += broadFold * 2.5f;
                    shade += broadFold;
                }

                height[y * size + x] = h;
                var idx = (y * size + x) * 4;
                // Warm natural unbleached-white cotton tone
                albedo[idx + 0] = (byte)Math.Clamp((int)MathF.Round(shade * 246f), 0, 255);
                albedo[idx + 1] = (byte)Math.Clamp((int)MathF.Round(shade * 244f), 0, 255);
                albedo[idx + 2] = (byte)Math.Clamp((int)MathF.Round(shade * 238f), 0, 255);
                albedo[idx + 3] = 255;
            }
        }

        BuildNormalMapFromHeight(height, size, strength: 1.9f, normal);
    }

    private static void CreateBlackBeltTextures(int size, out byte[] albedo, out byte[] normal)
    {
        albedo = new byte[size * size * 4];
        normal = new byte[size * size * 4];
        var height = new float[size * size];

        for (var y = 0; y < size; y++)
        {
            var v = (float)y / size;
            for (var x = 0; x < size; x++)
            {
                var u = (float)x / size;

                // Heavy woven cotton twill grain
                var weave = 0.5f + 0.5f * MathF.Sin((u * 140f + v * 35f) * MathF.Tau) * MathF.Cos((u * 70f - v * 70f) * MathF.Tau);

                // 5 crisp parallel stitched tracks running horizontally along the belt length (u)
                var stitch = 0f;
                for (var row = 0; row < 5; row++)
                {
                    var rowV = 0.22f + row * 0.14f;
                    var dist = MathF.Abs(v - rowV);
                    if (dist < 0.022f)
                    {
                        var dash = 0.5f + 0.5f * MathF.Sin(u * 95f * MathF.Tau);
                        var prof = MathF.Cos((dist / 0.022f) * MathF.PI * 0.5f);
                        stitch = MathF.Max(stitch, prof * (0.45f + 0.55f * dash));
                    }
                }

                // Subtle beveled darkening along top/bottom belt borders
                var border = MathF.Min(v, 1f - v);
                var edgeBevel = SmoothStep(0.04f, 0.16f, border);

                height[y * size + x] = 0.5f + weave * 0.22f - stitch * 0.42f;

                // Classic deep charcoal-black cotton with subtle satin sheen along stitched ridges
                var baseLum = (26f + weave * 11f + stitch * 7f) * (0.72f + 0.28f * edgeBevel);
                var rCol = baseLum * 0.98f;
                var gCol = baseLum * 1.00f;
                var bCol = baseLum * 1.08f;

                // Traditional embroidered crimson-and-gold master dan rank bar near the right belt tail tip (u in [0.85, 0.91])
                if (u is >= 0.855f and <= 0.915f && v is >= 0.14f and <= 0.86f)
                {
                    var isGoldTrim = u < 0.863f || u > 0.907f;
                    if (isGoldTrim)
                    {
                        rCol = 212f + weave * 18f;
                        gCol = 172f + weave * 16f;
                        bCol = 62f + weave * 10f;
                    }
                    else
                    {
                        rCol = 158f + weave * 14f;
                        gCol = 26f + weave * 6f;
                        bCol = 28f + weave * 6f;
                    }
                }

                var idx = (y * size + x) * 4;
                albedo[idx + 0] = (byte)Math.Clamp((int)MathF.Round(rCol), 0, 255);
                albedo[idx + 1] = (byte)Math.Clamp((int)MathF.Round(gCol), 0, 255);
                albedo[idx + 2] = (byte)Math.Clamp((int)MathF.Round(bCol), 0, 255);
                albedo[idx + 3] = 255;
            }
        }

        BuildNormalMapFromHeight(height, size, strength: 2.2f, normal);
    }

    private static void BuildNormalMapFromHeight(float[] height, int size, float strength, byte[] normal)
    {
        for (var y = 0; y < size; y++)
        {
            var ym = Math.Max(0, y - 1);
            var yp = Math.Min(size - 1, y + 1);
            for (var x = 0; x < size; x++)
            {
                var xm = Math.Max(0, x - 1);
                var xp = Math.Min(size - 1, x + 1);

                var dx = (height[y * size + xp] - height[y * size + xm]) * strength;
                var dy = (height[yp * size + x] - height[ym * size + x]) * strength;
                var n = Vector3.Normalize(new Vector3(-dx, -dy, 1f));

                var idx = (y * size + x) * 4;
                normal[idx + 0] = (byte)Math.Clamp((int)MathF.Round((n.X * 0.5f + 0.5f) * 255f), 0, 255);
                normal[idx + 1] = (byte)Math.Clamp((int)MathF.Round((n.Y * 0.5f + 0.5f) * 255f), 0, 255);
                normal[idx + 2] = (byte)Math.Clamp((int)MathF.Round((n.Z * 0.5f + 0.5f) * 255f), 0, 255);
                normal[idx + 3] = 255;
            }
        }
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// Measures cross-sectional torso, leg, and arm bounds directly from the normalized body mesh
    /// so the generated kimono fits any fighter GLB accurately without manual per-model tuning.
    /// </summary>
    private sealed class BodyProfile
    {
        private const int TorsoBins = 32;
        private const float TorsoMinY = 0.56f;
        private const float TorsoMaxY = 1.48f;

        private const int LegBins = 24;
        private const float LegMinY = 0.12f;
        private const float LegMaxY = 0.86f;

        private const int ArmBins = 12;
        private const float ArmMinX = 0.18f;
        private const float ArmMaxX = 0.44f;

        public float Scale { get; }
        public float NeckRx { get; }
        public float NeckRz { get; }
        public float NeckZCenter { get; }

        private readonly float[] _torsoRx = new float[TorsoBins];
        private readonly float[] _torsoZFront = new float[TorsoBins];
        private readonly float[] _torsoZBack = new float[TorsoBins];

        private readonly float[] _legCxL = new float[LegBins];
        private readonly float[] _legCzL = new float[LegBins];
        private readonly float[] _legRxL = new float[LegBins];
        private readonly float[] _legRzL = new float[LegBins];

        private readonly float[] _legCxR = new float[LegBins];
        private readonly float[] _legCzR = new float[LegBins];
        private readonly float[] _legRxR = new float[LegBins];
        private readonly float[] _legRzR = new float[LegBins];

        private readonly float[] _armCyL = new float[ArmBins];
        private readonly float[] _armCzL = new float[ArmBins];
        private readonly float[] _armRyL = new float[ArmBins];
        private readonly float[] _armRzL = new float[ArmBins];

        private readonly float[] _armCyR = new float[ArmBins];
        private readonly float[] _armCzR = new float[ArmBins];
        private readonly float[] _armRyR = new float[ArmBins];
        private readonly float[] _armRzR = new float[ArmBins];

        private BodyProfile(float scale, float neckRx, float neckRz, float neckZCenter)
        {
            Scale = scale;
            NeckRx = neckRx;
            NeckRz = neckRz;
            NeckZCenter = neckZCenter;
        }

        public static BodyProfile Measure(Vector3[] bodyPositions, float targetHeight)
        {
            var s = targetHeight / 1.75f;
            var invS = 1f / s;

            // Measure neck base around Y in [1.46, 1.52] (unscaled 1.75m coords)
            float nMinX = float.PositiveInfinity, nMaxX = float.NegativeInfinity;
            float nMinZ = float.PositiveInfinity, nMaxZ = float.NegativeInfinity;
            foreach (var v in bodyPositions)
            {
                var p = v * invS;
                if (p.Y is >= 1.46f and <= 1.52f && MathF.Abs(p.X) < 0.12f)
                {
                    nMinX = MathF.Min(nMinX, p.X);
                    nMaxX = MathF.Max(nMaxX, p.X);
                    nMinZ = MathF.Min(nMinZ, p.Z);
                    nMaxZ = MathF.Max(nMaxZ, p.Z);
                }
            }

            var neckRx = float.IsFinite(nMinX) ? Math.Clamp(0.5f * (nMaxX - nMinX), 0.055f, 0.088f) * s : 0.068f * s;
            var neckRz = float.IsFinite(nMinZ) ? Math.Clamp(0.5f * (nMaxZ - nMinZ), 0.055f, 0.088f) * s : 0.068f * s;
            var neckZc = float.IsFinite(nMinZ) ? 0.5f * (nMinZ + nMaxZ) * s : 0.025f * s;

            var profile = new BodyProfile(s, neckRx, neckRz, neckZc);

            // 1. Torso slices
            for (var b = 0; b < TorsoBins; b++)
            {
                var y = Lerp(TorsoMinY, TorsoMaxY, (b + 0.5f) / TorsoBins);
                var halfBand = 0.020f;
                // Exclude outstretched arms at chest/shoulder level
                var maxXFilter = y < 1.18f ? 0.225f : (y < 1.38f ? 0.205f : 0.215f);

                float maxAbsX = 0f;
                float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
                var count = 0;
                foreach (var v in bodyPositions)
                {
                    var p = v * invS;
                    if (MathF.Abs(p.Y - y) <= halfBand && MathF.Abs(p.X) <= maxXFilter)
                    {
                        maxAbsX = MathF.Max(maxAbsX, MathF.Abs(p.X));
                        minZ = MathF.Min(minZ, p.Z);
                        maxZ = MathF.Max(maxZ, p.Z);
                        count++;
                    }
                }

                if (count >= 4)
                {
                    profile._torsoRx[b] = Math.Clamp(maxAbsX, 0.08f, 0.23f) * s;
                    profile._torsoZFront[b] = Math.Clamp(maxZ, 0.04f, 0.20f) * s;
                    profile._torsoZBack[b] = Math.Clamp(minZ, -0.15f, 0.02f) * s;
                }
                else
                {
                    profile._torsoRx[b] = 0.165f * s;
                    profile._torsoZFront[b] = 0.135f * s;
                    profile._torsoZBack[b] = -0.065f * s;
                }
            }
            SmoothArray(profile._torsoRx, 2);
            SmoothArray(profile._torsoZFront, 2);
            SmoothArray(profile._torsoZBack, 2);

            // 2. Left & right leg slices
            MeasureLegs(bodyPositions, invS, s, isLeft: true, profile._legCxL, profile._legCzL, profile._legRxL, profile._legRzL);
            MeasureLegs(bodyPositions, invS, s, isLeft: false, profile._legCxR, profile._legCzR, profile._legRxR, profile._legRzR);

            // 3. Left & right arm slices
            MeasureArms(bodyPositions, invS, s, isLeft: true, profile._armCyL, profile._armCzL, profile._armRyL, profile._armRzL);
            MeasureArms(bodyPositions, invS, s, isLeft: false, profile._armCyR, profile._armCzR, profile._armRyR, profile._armRzR);

            return profile;
        }

        private static void MeasureLegs(
            Vector3[] bodyPositions,
            float invS,
            float s,
            bool isLeft,
            float[] cxArr,
            float[] czArr,
            float[] rxArr,
            float[] rzArr)
        {
            var sign = isLeft ? 1f : -1f;
            for (var b = 0; b < LegBins; b++)
            {
                var y = Lerp(LegMinY, LegMaxY, (b + 0.5f) / LegBins);
                float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
                float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
                var count = 0;

                foreach (var v in bodyPositions)
                {
                    var p = v * invS;
                    if (MathF.Abs(p.Y - y) <= 0.022f && p.X * sign > 0.004f)
                    {
                        minX = MathF.Min(minX, p.X);
                        maxX = MathF.Max(maxX, p.X);
                        minZ = MathF.Min(minZ, p.Z);
                        maxZ = MathF.Max(maxZ, p.Z);
                        count++;
                    }
                }

                if (count >= 4)
                {
                    cxArr[b] = 0.5f * (minX + maxX) * s;
                    czArr[b] = 0.5f * (minZ + maxZ) * s;
                    rxArr[b] = Math.Clamp(0.5f * (maxX - minX), 0.032f, 0.105f) * s;
                    rzArr[b] = Math.Clamp(0.5f * (maxZ - minZ), 0.035f, 0.115f) * s;
                }
                else
                {
                    var t = (y - LegMinY) / (LegMaxY - LegMinY);
                    cxArr[b] = sign * Lerp(0.180f, 0.105f, t) * s;
                    czArr[b] = 0.025f * s;
                    rxArr[b] = Lerp(0.042f, 0.088f, t) * s;
                    rzArr[b] = Lerp(0.046f, 0.095f, t) * s;
                }
            }
            SmoothArray(cxArr, 2);
            SmoothArray(czArr, 2);
            SmoothArray(rxArr, 2);
            SmoothArray(rzArr, 2);
        }

        private static void MeasureArms(
            Vector3[] bodyPositions,
            float invS,
            float s,
            bool isLeft,
            float[] cyArr,
            float[] czArr,
            float[] ryArr,
            float[] rzArr)
        {
            var sign = isLeft ? 1f : -1f;
            for (var b = 0; b < ArmBins; b++)
            {
                var xAbs = Lerp(ArmMinX, ArmMaxX, (b + 0.5f) / ArmBins);
                // Expected A-pose arm centerline height/depth to avoid grabbing hip vertices at small |X|.
                var expectedY = Lerp(1.37f, 1.11f, (xAbs - ArmMinX) / (ArmMaxX - ArmMinX));
                float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
                float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
                var count = 0;

                foreach (var v in bodyPositions)
                {
                    var p = v * invS;
                    if (MathF.Abs(p.X * sign - xAbs) <= 0.022f && MathF.Abs(p.Y - expectedY) <= 0.14f)
                    {
                        minY = MathF.Min(minY, p.Y);
                        maxY = MathF.Max(maxY, p.Y);
                        minZ = MathF.Min(minZ, p.Z);
                        maxZ = MathF.Max(maxZ, p.Z);
                        count++;
                    }
                }

                if (count >= 4)
                {
                    cyArr[b] = 0.5f * (minY + maxY) * s;
                    czArr[b] = 0.5f * (minZ + maxZ) * s;
                    ryArr[b] = Math.Clamp(0.5f * (maxY - minY), 0.038f, 0.088f) * s;
                    rzArr[b] = Math.Clamp(0.5f * (maxZ - minZ), 0.038f, 0.082f) * s;
                }
                else
                {
                    var t = (xAbs - ArmMinX) / (ArmMaxX - ArmMinX);
                    cyArr[b] = Lerp(1.38f, 1.12f, t) * s;
                    czArr[b] = Lerp(0.015f, 0.115f, t) * s;
                    ryArr[b] = Lerp(0.072f, 0.052f, t) * s;
                    rzArr[b] = Lerp(0.060f, 0.052f, t) * s;
                }
            }
            SmoothArray(cyArr, 2);
            SmoothArray(czArr, 2);
            SmoothArray(ryArr, 2);
            SmoothArray(rzArr, 2);
        }

        private static void SmoothArray(float[] arr, int passes)
        {
            var tmp = new float[arr.Length];
            for (var p = 0; p < passes; p++)
            {
                for (var i = 0; i < arr.Length; i++)
                {
                    var prev = arr[Math.Max(0, i - 1)];
                    var curr = arr[i];
                    var next = arr[Math.Min(arr.Length - 1, i + 1)];
                    tmp[i] = 0.25f * prev + 0.50f * curr + 0.25f * next;
                }
                Array.Copy(tmp, arr, arr.Length);
            }
        }

        public float TorsoCenterZ(float y)
        {
            SampleTorso(y, out _, out var zf, out var zb);
            return 0.5f * (zf + zb);
        }

        public void SampleTorso(float y, out float rx, out float zFront, out float zBack)
        {
            var yNorm = y / Scale;
            var f = Math.Clamp((yNorm - TorsoMinY) / (TorsoMaxY - TorsoMinY), 0f, 1f) * (TorsoBins - 1);
            var i0 = (int)MathF.Floor(f);
            var i1 = Math.Min(TorsoBins - 1, i0 + 1);
            var t = f - i0;
            rx = Lerp(_torsoRx[i0], _torsoRx[i1], t);
            zFront = Lerp(_torsoZFront[i0], _torsoZFront[i1], t);
            zBack = Lerp(_torsoZBack[i0], _torsoZBack[i1], t);
        }

        public void SampleLeg(float y, bool isLeft, out float cx, out float cz, out float rx, out float rz)
        {
            var yNorm = y / Scale;
            var f = Math.Clamp((yNorm - LegMinY) / (LegMaxY - LegMinY), 0f, 1f) * (LegBins - 1);
            var i0 = (int)MathF.Floor(f);
            var i1 = Math.Min(LegBins - 1, i0 + 1);
            var t = f - i0;
            if (isLeft)
            {
                cx = Lerp(_legCxL[i0], _legCxL[i1], t);
                cz = Lerp(_legCzL[i0], _legCzL[i1], t);
                rx = Lerp(_legRxL[i0], _legRxL[i1], t);
                rz = Lerp(_legRzL[i0], _legRzL[i1], t);
            }
            else
            {
                cx = Lerp(_legCxR[i0], _legCxR[i1], t);
                cz = Lerp(_legCzR[i0], _legCzR[i1], t);
                rx = Lerp(_legRxR[i0], _legRxR[i1], t);
                rz = Lerp(_legRzR[i0], _legRzR[i1], t);
            }
        }

        public void SampleArm(float xAbs, bool isLeft, out float cy, out float cz, out float ry, out float rz)
        {
            var xNorm = xAbs / Scale;
            var f = Math.Clamp((xNorm - ArmMinX) / (ArmMaxX - ArmMinX), 0f, 1f) * (ArmBins - 1);
            var i0 = (int)MathF.Floor(f);
            var i1 = Math.Min(ArmBins - 1, i0 + 1);
            var t = f - i0;
            if (isLeft)
            {
                cy = Lerp(_armCyL[i0], _armCyL[i1], t);
                cz = Lerp(_armCzL[i0], _armCzL[i1], t);
                ry = Lerp(_armRyL[i0], _armRyL[i1], t);
                rz = Lerp(_armRzL[i0], _armRzL[i1], t);
            }
            else
            {
                cy = Lerp(_armCyR[i0], _armCyR[i1], t);
                cz = Lerp(_armCzR[i0], _armCzR[i1], t);
                ry = Lerp(_armRyR[i0], _armRyR[i1], t);
                rz = Lerp(_armRzR[i0], _armRzR[i1], t);
            }
        }
    }

    private sealed class NearestBodySkinTransfer
    {
        private readonly Vector3[] _positions;
        private readonly Vector4[] _joints;
        private readonly Vector4[] _weights;
        private readonly int _stride;

        public NearestBodySkinTransfer(Vector3[] positions, Vector4[] joints, Vector4[] weights)
        {
            _positions = positions;
            _joints = joints;
            _weights = weights;
            // Subsample every 3rd vertex for fast nearest-neighbor lookup across 14k body vertices.
            _stride = positions.Length > 4000 ? 3 : 1;
        }

        public void Transfer(Vector3 position, out Vector4 joints, out Vector4 weights)
        {
            var bestIdx = 0;
            var bestDistSq = float.PositiveInfinity;
            for (var i = 0; i < _positions.Length; i += _stride)
            {
                var d = Vector3.DistanceSquared(position, _positions[i]);
                if (d < bestDistSq)
                {
                    bestDistSq = d;
                    bestIdx = i;
                }
            }
            joints = _joints[bestIdx];
            weights = _weights[bestIdx];
        }
    }

    private sealed class MeshBuilder
    {
        public List<Vector3> Positions { get; } = [];
        public List<Vector3> Normals { get; } = [];
        public List<Vector2> Uvs { get; } = [];
        public List<uint> Indices { get; } = [];

        public int AddVertex(Vector3 position, Vector3 normal, Vector2 uv)
        {
            var idx = Positions.Count;
            Positions.Add(position);
            Normals.Add(normal);
            Uvs.Add(uv);
            return idx;
        }

        public void AddQuad(int a, int b, int c, int d)
        {
            Indices.Add((uint)a);
            Indices.Add((uint)b);
            Indices.Add((uint)c);
            Indices.Add((uint)a);
            Indices.Add((uint)c);
            Indices.Add((uint)d);
        }

        public void ComputeSmoothNormals()
        {
            var accum = new Vector3[Positions.Count];
            for (var i = 0; i < Indices.Count; i += 3)
            {
                var i0 = (int)Indices[i];
                var i1 = (int)Indices[i + 1];
                var i2 = (int)Indices[i + 2];
                var faceNormal = Vector3.Cross(Positions[i1] - Positions[i0], Positions[i2] - Positions[i0]);
                accum[i0] += faceNormal;
                accum[i1] += faceNormal;
                accum[i2] += faceNormal;
            }
            for (var i = 0; i < accum.Length; i++)
            {
                Normals[i] = accum[i].LengthSquared() > 1e-12f
                    ? Vector3.Normalize(accum[i])
                    : Vector3.UnitY;
            }
        }

        public LaboratoryCharacterModel.SkinnedPrimitiveRaw ToPrimitive(
            string? texture,
            Vector3 colorFactor,
            float roughnessFactor,
            string? normalTexture,
            float normalScale,
            NearestBodySkinTransfer? skinTransfer)
        {
            var posArr = Positions.ToArray();
            var normArr = Normals.ToArray();
            var uvArr = Uvs.ToArray();
            var joints = new Vector4[posArr.Length];
            var weights = new Vector4[posArr.Length];

            if (skinTransfer != null)
            {
                for (var i = 0; i < posArr.Length; i++)
                    skinTransfer.Transfer(posArr[i], out joints[i], out weights[i]);
            }
            else
            {
                Array.Fill(weights, new Vector4(1f, 0f, 0f, 0f));
            }

            return new LaboratoryCharacterModel.SkinnedPrimitiveRaw(
                texture,
                Transparent: false,
                colorFactor,
                AlphaFactor: 1.0f,
                EmissiveFactor: Vector3.Zero,
                posArr,
                normArr,
                uvArr,
                joints,
                weights,
                Indices.ToArray(),
                NormalTexture: normalTexture,
                RoughnessFactor: roughnessFactor,
                NormalScale: normalScale,
                MetallicRoughnessTexture: null,
                MetallicFactor: 0.0f,
                OcclusionTexture: null,
                OcclusionStrength: 1.0f,
                SurfaceKind: LaboratorySurfaceKind.Default);
        }
    }
}
