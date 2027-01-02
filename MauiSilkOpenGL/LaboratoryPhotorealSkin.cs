using System.Numerics;
using StbImageSharp;

namespace MauiSilkOpenGL;

/// <summary>
/// Runtime photorealistic skin projector for selected laboratory characters.
/// Never modifies any .glb asset on disk: loads high-resolution synthetic studio source photos
/// of face, hands (dorsal + palm), and feet (top + sole) from Resources/Raw/SkinPacks/,
/// splits the MakeHuman body mesh at runtime into dedicated high-resolution UDIM-style sub-meshes
/// (Head, Hands, Feet, Body), projects the photos in 3D onto each dedicated texture (preserving
/// full native photo sharpness up to 4096px per body part), adapts skin tone to each character's
/// complexion, and synthesizes matching tangent-space Normal, Metallic-Roughness, and AO maps.
/// </summary>
internal static class LaboratoryPhotorealSkin
{
    private const string PackDirectory = "SkinPacks";

    internal enum SkinProfile
    {
        Male,
        Female
    }

    private enum BodyRegion : byte
    {
        Body = 0,
        Head = 1,
        Hands = 2,
        Feet = 3
    }

    private readonly record struct OrthoCamera(
        Vector3 Origin,
        Vector3 AxisU,
        Vector3 AxisV,
        Vector3 AxisD,
        float HalfExtent);

    private sealed record PreparedPhoto(
        int Width,
        int Height,
        byte[] Rgb,
        byte[] FgAlpha,
        Vector3 MedianSkinRgb);

    public static SkinProfile? TryGetProfile(string assetPath)
    {
        if (string.IsNullOrWhiteSpace(assetPath))
            return null;

        var name = Path.GetFileNameWithoutExtension(assetPath);
        if (name.StartsWith("fighter", StringComparison.OrdinalIgnoreCase))
            return SkinProfile.Male;

        if (name.StartsWith("woman", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("office_female", StringComparison.OrdinalIgnoreCase))
            return SkinProfile.Female;

        return null;
    }

    public static void TryApply(
        string assetPath,
        string texturePrefix,
        float modelScale,
        List<LaboratoryCharacterModel.SkinnedPrimitiveRaw> rawPrimitives,
        ref LaboratoryCharacterTexture[] textures,
        GraphicsQualitySettings quality)
    {
        var profile = TryGetProfile(assetPath);
        if (!profile.HasValue || rawPrimitives.Count == 0)
            return;

        var bodyIndex = FindPrimaryBodyPrimitiveIndex(rawPrimitives);
        if (bodyIndex < 0)
            return;

        var bodyPrimitive = rawPrimitives[bodyIndex];
        if (string.IsNullOrEmpty(bodyPrimitive.Texture) || bodyPrimitive.Indices.Length < 9)
            return;

        var baseTexIndex = Array.FindIndex(
            textures,
            t => string.Equals(t.Name, bodyPrimitive.Texture, StringComparison.Ordinal));
        if (baseTexIndex < 0)
            return;

        var prefix = profile.Value == SkinProfile.Male ? "male" : "female";
        var facePhoto = LoadAndPreparePhoto($"{PackDirectory}/{prefix}_face.jpg", isFace: true);
        var handDorsal = LoadAndPreparePhoto($"{PackDirectory}/{prefix}_hand_dorsal.jpg", isFace: false);
        var handPalm = LoadAndPreparePhoto($"{PackDirectory}/{prefix}_hand_palm.jpg", isFace: false);
        var footTop = LoadAndPreparePhoto($"{PackDirectory}/{prefix}_foot_top.jpg", isFace: false);
        var footSole = LoadAndPreparePhoto($"{PackDirectory}/{prefix}_foot_sole.jpg", isFace: false);

        if (facePhoto == null && handDorsal == null && footTop == null)
            return;

        // 1. Classify connected UV islands of the MakeHuman body mesh (zero partial triangles).
        var (bodyTris, headTris, handTris, footTris) = SplitByUvIslands(bodyPrimitive);
        if (headTris.Count == 0 && handTris.Count == 0 && footTris.Count == 0)
            return;

        // 2. Measure the GLB's own base body skin tone from the torso UV region so all projected
        //    parts match this character's natural complexion (fair, tan, dark, etc.) with no seams.
        var baseTex = textures[baseTexIndex];
        var targetBodySkin = SampleTorsoSkinColor(baseTex);
        var refFaceSkin = facePhoto?.MedianSkinRgb ?? new Vector3(218f, 158f, 126f);
        ComputeToneScale(targetBodySkin, refFaceSkin, out var toneScale, out var isDarkSkin);

        var textureList = new List<LaboratoryCharacterTexture>(textures);
        var addedPrimitives = new List<LaboratoryCharacterModel.SkinnedPrimitiveRaw>(3);

        // 3. Dedicated high-resolution HEAD / FACE sub-mesh & textures.
        if (headTris.Count > 0 && facePhoto != null)
        {
            var headSub = BuildRemappedSubPrimitive(bodyPrimitive, headTris, out _, out _);
            var faceCam = ComputeFaceCamera(headSub.Positions, modelScale);
            var (tileW, tileH) = ChooseHeadTileSize(facePhoto, quality);

            var albedo = ProjectSingleViewToUv(
                headSub,
                facePhoto,
                faceCam,
                tileW,
                tileH,
                toneScale,
                isDarkSkin,
                refFaceSkin,
                mirrorNegX: false,
                out var validMask,
                out var posMap,
                out var nrmMap);

            var texBaseName = $"{texturePrefix}:photoreal_head";
            var headPrim = CreateRegionPrimitive(
                headSub,
                texBaseName,
                albedo,
                validMask,
                posMap,
                nrmMap,
                tileW,
                tileH,
                BodyRegion.Head,
                profile.Value,
                quality,
                textureList);
            addedPrimitives.Add(headPrim);

            // Also project the lower neck/collarbone onto the V-neck island of the remaining Body texture
            // so the open kimono lapel blends seamlessly with the photorealistic head/neck.
            if (bodyTris.Count > 0)
            {
                var updatedBase = PatchBodyCollarFromFace(
                    baseTex,
                    bodyPrimitive,
                    bodyTris,
                    facePhoto,
                    faceCam,
                    toneScale,
                    refFaceSkin);
                textureList[baseTexIndex] = updatedBase;
            }
        }

        // 4. Dedicated high-resolution HANDS sub-mesh & textures (dorsal + palm blended by normal).
        if (handTris.Count > 0 && (handDorsal != null || handPalm != null))
        {
            var handSub = BuildRemappedSubPrimitive(bodyPrimitive, handTris, out _, out _);
            var headTopY = FindMaxY(bodyPrimitive.Positions);
            var (dorsalCam, palmCam) = ComputeHandCameras(handSub.Positions, headTopY, modelScale);
            var maxSrc = Math.Max(handDorsal?.Width ?? 0, handPalm?.Width ?? 0);
            var (tileW, tileH) = ChoosePairTileSize(maxSrc, quality);

            var dorsalTone = ComputeHarmonizedTone(targetBodySkin, handDorsal?.MedianSkinRgb ?? refFaceSkin, toneScale, isDarkSkin, 0.78f);
            var palmTone = ComputeHarmonizedTone(targetBodySkin, handPalm?.MedianSkinRgb ?? refFaceSkin, toneScale, isDarkSkin, 0.72f);

            var albedo = ProjectDualViewToUv(
                handSub,
                handDorsal,
                dorsalCam,
                dorsalTone,
                handPalm,
                palmCam,
                palmTone,
                tileW,
                tileH,
                isDarkSkin,
                refFaceSkin,
                mirrorNegX: true,
                out var validMask,
                out var posMap,
                out var nrmMap);

            var texBaseName = $"{texturePrefix}:photoreal_hands";
            var handPrim = CreateRegionPrimitive(
                handSub,
                texBaseName,
                albedo,
                validMask,
                posMap,
                nrmMap,
                tileW,
                tileH,
                BodyRegion.Hands,
                profile.Value,
                quality,
                textureList);
            addedPrimitives.Add(handPrim);
        }

        // 5. Dedicated high-resolution FEET sub-mesh & textures (top + sole blended by normal).
        if (footTris.Count > 0 && (footTop != null || footSole != null))
        {
            var footSub = BuildRemappedSubPrimitive(bodyPrimitive, footTris, out _, out _);
            var (topCam, soleCam) = ComputeFootCameras(footSub.Positions, modelScale, profile.Value);
            var maxSrc = Math.Max(footTop?.Width ?? 0, footSole?.Width ?? 0);
            var (tileW, tileH) = ChoosePairTileSize(maxSrc, quality);

            var topTone = ComputeHarmonizedTone(targetBodySkin, footTop?.MedianSkinRgb ?? refFaceSkin, toneScale, isDarkSkin, 0.80f);
            var soleTone = ComputeHarmonizedTone(targetBodySkin, footSole?.MedianSkinRgb ?? refFaceSkin, toneScale, isDarkSkin, 0.72f);

            var albedo = ProjectDualViewToUv(
                footSub,
                footTop,
                topCam,
                topTone,
                footSole,
                soleCam,
                soleTone,
                tileW,
                tileH,
                isDarkSkin,
                refFaceSkin,
                mirrorNegX: true,
                out var validMask,
                out var posMap,
                out var nrmMap);

            var texBaseName = $"{texturePrefix}:photoreal_feet";
            var footPrim = CreateRegionPrimitive(
                footSub,
                texBaseName,
                albedo,
                validMask,
                posMap,
                nrmMap,
                tileW,
                tileH,
                BodyRegion.Feet,
                profile.Value,
                quality,
                textureList);
            addedPrimitives.Add(footPrim);
        }

        if (addedPrimitives.Count == 0)
            return;

        // Replace original body primitive with the remaining Body triangles (torso/forearms/ankles/eyesockets)
        // and append the dedicated high-res Head, Hands, and Feet sub-primitives.
        if (bodyTris.Count > 0)
        {
            var bodyRemaining = bodyPrimitive with
            {
                Indices = bodyTris.ToArray(),
                SurfaceKind = LaboratorySurfaceKind.Skin
            };
            rawPrimitives[bodyIndex] = bodyRemaining;
            rawPrimitives.AddRange(addedPrimitives);
        }
        else
        {
            rawPrimitives[bodyIndex] = addedPrimitives[0];
            for (var i = 1; i < addedPrimitives.Count; i++)
                rawPrimitives.Add(addedPrimitives[i]);
        }

        textures = textureList.ToArray();
    }

    private static (int Width, int Height) ChooseHeadTileSize(PreparedPhoto facePhoto, GraphicsQualitySettings q)
    {
        var maxSrc = Math.Max(facePhoto.Width, facePhoto.Height);
        return q.Quality switch
        {
            GraphicsQuality.Low => (512, 512),
            GraphicsQuality.Medium => (1024, 1024),
            GraphicsQuality.High => maxSrc > 1024 ? (2048, 2048) : (1024, 2048),
            GraphicsQuality.Ultra => maxSrc > 2048 ? (4096, 4096) : (2048, 2048),
            _ => (1024, 1024)
        };
    }

    private static (int Width, int Height) ChoosePairTileSize(int maxSrcDim, GraphicsQualitySettings q)
    {
        // Left + right hand or foot UV islands have ~2:1 aspect ratio, so 2:1 power-of-two tiles give square texels.
        return q.Quality switch
        {
            GraphicsQuality.Low => (512, 256),
            GraphicsQuality.Medium => (1024, 512),
            GraphicsQuality.High => (2048, 1024),
            GraphicsQuality.Ultra => maxSrcDim > 1536 ? (4096, 2048) : (2048, 1024),
            _ => (1024, 512)
        };
    }

    private static int FindPrimaryBodyPrimitiveIndex(List<LaboratoryCharacterModel.SkinnedPrimitiveRaw> primitives)
    {
        for (var i = 0; i < primitives.Count; i++)
        {
            if (!primitives[i].Transparent && primitives[i].SurfaceKind == LaboratorySurfaceKind.Skin)
                return i;
        }
        for (var i = 0; i < primitives.Count; i++)
        {
            if (!primitives[i].Transparent && !string.IsNullOrEmpty(primitives[i].Texture))
                return i;
        }
        return -1;
    }

    private static (List<uint> Body, List<uint> Head, List<uint> Hands, List<uint> Feet) SplitByUvIslands(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw primitive)
    {
        var vertCount = primitive.Positions.Length;
        var indices = primitive.Indices;
        var uvs = primitive.TextureCoordinates;

        // Disjoint-set union over shared vertex indices finds exact disconnected UV islands.
        var parent = new int[vertCount];
        for (var i = 0; i < vertCount; i++)
            parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb)
                parent[ra] = rb;
        }

        for (var i = 0; i < indices.Length; i += 3)
        {
            var a = (int)indices[i];
            var b = (int)indices[i + 1];
            var c = (int)indices[i + 2];
            Union(a, b);
            Union(b, c);
        }

        var bounds = new Dictionary<int, (float UMin, float UMax, float VMin, float VMax, int TriCount)>();
        for (var i = 0; i < indices.Length; i += 3)
        {
            var r = Find((int)indices[i]);
            if (!bounds.TryGetValue(r, out var b))
                b = (float.PositiveInfinity, float.NegativeInfinity, float.PositiveInfinity, float.NegativeInfinity, 0);

            for (var k = 0; k < 3; k++)
            {
                var uv = uvs[indices[i + k]];
                if (uv.X < b.UMin) b.UMin = uv.X;
                if (uv.X > b.UMax) b.UMax = uv.X;
                if (uv.Y < b.VMin) b.VMin = uv.Y;
                if (uv.Y > b.VMax) b.VMax = uv.Y;
            }
            b.TriCount++;
            bounds[r] = b;
        }

        var rootRegion = new Dictionary<int, BodyRegion>(bounds.Count);
        foreach (var (root, b) in bounds)
        {
            if (b.TriCount >= 400 && b.UMin > 0.60f && b.VMin > 0.12f && b.VMax < 0.86f)
                rootRegion[root] = BodyRegion.Head;
            else if (b.TriCount >= 400 && b.UMin > 0.34f && b.UMax < 0.78f && b.VMax < 0.22f)
                rootRegion[root] = BodyRegion.Hands;
            else if (b.TriCount >= 400 && b.UMax < 0.38f && b.VMax < 0.20f)
                rootRegion[root] = BodyRegion.Feet;
            else
                rootRegion[root] = BodyRegion.Body;
        }

        var bodyTris = new List<uint>(indices.Length / 2);
        var headTris = new List<uint>(indices.Length / 3);
        var handTris = new List<uint>(indices.Length / 3);
        var footTris = new List<uint>(indices.Length / 4);

        for (var i = 0; i < indices.Length; i += 3)
        {
            var r = Find((int)indices[i]);
            var dst = rootRegion[r] switch
            {
                BodyRegion.Head => headTris,
                BodyRegion.Hands => handTris,
                BodyRegion.Feet => footTris,
                _ => bodyTris
            };
            dst.Add(indices[i]);
            dst.Add(indices[i + 1]);
            dst.Add(indices[i + 2]);
        }

        return (bodyTris, headTris, handTris, footTris);
    }

    private static LaboratoryCharacterModel.SkinnedPrimitiveRaw BuildRemappedSubPrimitive(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw src,
        List<uint> triIndices,
        out Vector2 uvMin,
        out Vector2 uvMax)
    {
        var remap = new Dictionary<uint, uint>(triIndices.Count / 2);
        var newIndices = new uint[triIndices.Count];
        var oldVertList = new List<uint>(triIndices.Count / 2);

        var minU = float.PositiveInfinity;
        var maxU = float.NegativeInfinity;
        var minV = float.PositiveInfinity;
        var maxV = float.NegativeInfinity;

        for (var i = 0; i < triIndices.Count; i++)
        {
            var oldIdx = triIndices[i];
            if (!remap.TryGetValue(oldIdx, out var newIdx))
            {
                newIdx = (uint)oldVertList.Count;
                remap[oldIdx] = newIdx;
                oldVertList.Add(oldIdx);

                var uv = src.TextureCoordinates[oldIdx];
                if (uv.X < minU) minU = uv.X;
                if (uv.X > maxU) maxU = uv.X;
                if (uv.Y < minV) minV = uv.Y;
                if (uv.Y > maxV) maxV = uv.Y;
            }
            newIndices[i] = newIdx;
        }

        uvMin = new Vector2(minU, minV);
        uvMax = new Vector2(maxU, maxV);

        const float pad = 0.025f;
        var invU = (1f - 2f * pad) / MathF.Max(maxU - minU, 1e-5f);
        var invV = (1f - 2f * pad) / MathF.Max(maxV - minV, 1e-5f);

        var n = oldVertList.Count;
        var positions = new Vector3[n];
        var normals = new Vector3[n];
        var texCoords = new Vector2[n];
        var joints = new Vector4[n];
        var weights = new Vector4[n];

        for (var i = 0; i < n; i++)
        {
            var o = oldVertList[i];
            positions[i] = src.Positions[o];
            normals[i] = src.Normals[o];
            var uv = src.TextureCoordinates[o];
            texCoords[i] = new Vector2(pad + (uv.X - minU) * invU, pad + (uv.Y - minV) * invV);
            joints[i] = src.Joints[o];
            weights[i] = src.Weights[o];
        }

        return src with
        {
            Positions = positions,
            Normals = normals,
            TextureCoordinates = texCoords,
            Joints = joints,
            Weights = weights,
            Indices = newIndices,
            SurfaceKind = LaboratorySurfaceKind.Skin
        };
    }

    private static OrthoCamera ComputeFaceCamera(Vector3[] headPositions, float scale)
    {
        var maxY = FindMaxY(headPositions);
        var headCutY = maxY - 0.30f * scale;
        var hy0 = float.PositiveInfinity;
        var hy1 = float.NegativeInfinity;
        for (var i = 0; i < headPositions.Length; i++)
        {
            var y = headPositions[i].Y;
            if (y >= headCutY)
            {
                if (y < hy0) hy0 = y;
                if (y > hy1) hy1 = y;
            }
        }
        if (!float.IsFinite(hy0))
        {
            hy0 = maxY - 0.30f * scale;
            hy1 = maxY;
        }

        var origin = new Vector3(0f, (hy0 + hy1) * 0.5f + 0.005f * scale, 0f);
        return new OrthoCamera(origin, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 0.165f * scale);
    }

    private static (OrthoCamera Dorsal, OrthoCamera Palm) ComputeHandCameras(Vector3[] handPositions, float bodyTopY, float scale)
    {
        var xCut = 0.25f * scale;
        var sum = Vector3.Zero;
        var count = 0;
        for (var i = 0; i < handPositions.Length; i++)
        {
            if (handPositions[i].X > xCut)
            {
                sum += handPositions[i];
                count++;
            }
        }
        if (count < 8)
            return (
                new OrthoCamera(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 0.12f * scale),
                new OrthoCamera(Vector3.Zero, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ, 0.12f * scale));

        var center = sum / count;
        double cxx = 0, cxy = 0, cxz = 0, cyy = 0, cyz = 0, czz = 0;
        for (var i = 0; i < handPositions.Length; i++)
        {
            if (handPositions[i].X <= xCut) continue;
            var d = handPositions[i] - center;
            cxx += d.X * d.X; cxy += d.X * d.Y; cxz += d.X * d.Z;
            cyy += d.Y * d.Y; cyz += d.Y * d.Z; czz += d.Z * d.Z;
        }

        JacobiEigen3x3(cxx, cxy, cxz, cyy, cyz, czz, out var axisD, out _, out var axisV);

        // Orient axisV from shoulder toward fingertips, and axisD upward toward dorsal hand back.
        var shoulder = new Vector3(0.20f * scale, bodyTopY - 0.39f * scale, 0f);
        if (Vector3.Dot(axisV, center - shoulder) < 0f)
            axisV = -axisV;
        if (axisD.Y < 0f)
            axisD = -axisD;

        var axisU = Vector3.Normalize(Vector3.Cross(axisV, axisD));
        axisV = Vector3.Normalize(Vector3.Cross(axisD, axisU));

        float uMin = float.PositiveInfinity, uMax = float.NegativeInfinity;
        float vMin = float.PositiveInfinity, vMax = float.NegativeInfinity;
        for (var i = 0; i < handPositions.Length; i++)
        {
            if (handPositions[i].X <= xCut) continue;
            var d = handPositions[i] - center;
            var pu = Vector3.Dot(d, axisU);
            var pv = Vector3.Dot(d, axisV);
            if (pu < uMin) uMin = pu;
            if (pu > uMax) uMax = pu;
            if (pv < vMin) vMin = pv;
            if (pv > vMax) vMax = pv;
        }

        var origin = center + axisU * ((uMin + uMax) * 0.5f) + axisV * ((vMin + vMax) * 0.5f - 0.015f * scale);
        var half = MathF.Max((uMax - uMin) * 0.5f, (vMax - vMin) * 0.5f + 0.015f * scale) * 1.18f;

        var dorsal = new OrthoCamera(origin, axisU, axisV, axisD, half);
        var palm = new OrthoCamera(origin, -axisU, axisV, -axisD, half);
        return (dorsal, palm);
    }

    private static (OrthoCamera Top, OrthoCamera Sole) ComputeFootCameras(Vector3[] footPositions, float scale, SkinProfile profile)
    {
        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
        float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
        for (var i = 0; i < footPositions.Length; i++)
        {
            var p = footPositions[i];
            if (p.X <= 0f) continue;
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Z < minZ) minZ = p.Z;
            if (p.Z > maxZ) maxZ = p.Z;
        }

        var origin = new Vector3((minX + maxX) * 0.5f, 0.05f * scale, (minZ + maxZ) * 0.5f);
        var half = (profile == SkinProfile.Male ? 0.145f : 0.135f) * scale;
        var top = new OrthoCamera(origin, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY, half);
        var sole = new OrthoCamera(origin, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitY, half);
        return (top, sole);
    }

    private static void JacobiEigen3x3(
        double a00, double a01, double a02, double a11, double a12, double a22,
        out Vector3 minVec, out Vector3 midVec, out Vector3 maxVec)
    {
        var a = new double[3, 3]
        {
            { a00, a01, a02 },
            { a01, a11, a12 },
            { a02, a12, a22 }
        };
        var v = new double[3, 3]
        {
            { 1, 0, 0 },
            { 0, 1, 0 },
            { 0, 0, 1 }
        };

        for (var iter = 0; iter < 15; iter++)
        {
            int p = 0, q = 1;
            var maxOff = Math.Abs(a[0, 1]);
            if (Math.Abs(a[0, 2]) > maxOff) { maxOff = Math.Abs(a[0, 2]); p = 0; q = 2; }
            if (Math.Abs(a[1, 2]) > maxOff) { maxOff = Math.Abs(a[1, 2]); p = 1; q = 2; }
            if (maxOff < 1e-12)
                break;

            var diff = a[q, q] - a[p, p];
            var tau = diff / (2.0 * a[p, q]);
            var t = tau >= 0 ? 1.0 / (tau + Math.Sqrt(1.0 + tau * tau)) : -1.0 / (-tau + Math.Sqrt(1.0 + tau * tau));
            var c = 1.0 / Math.Sqrt(1.0 + t * t);
            var s = t * c;

            var app = a[p, p];
            var aqq = a[q, q];
            var apq = a[p, q];
            a[p, p] = app - t * apq;
            a[q, q] = aqq + t * apq;
            a[p, q] = a[q, p] = 0.0;

            for (var r = 0; r < 3; r++)
            {
                if (r == p || r == q) continue;
                var arp = a[r, p];
                var arq = a[r, q];
                a[r, p] = a[p, r] = c * arp - s * arq;
                a[r, q] = a[q, r] = s * arp + c * arq;
            }

            for (var r = 0; r < 3; r++)
            {
                var vrp = v[r, p];
                var vrq = v[r, q];
                v[r, p] = c * vrp - s * vrq;
                v[r, q] = s * vrp + c * vrq;
            }
        }

        var order = new[] { 0, 1, 2 };
        Array.Sort(order, (i, j) => a[i, i].CompareTo(a[j, j]));
        Vector3 Col(int col) => Vector3.Normalize(new Vector3((float)v[0, col], (float)v[1, col], (float)v[2, col]));
        minVec = Col(order[0]);
        midVec = Col(order[1]);
        maxVec = Col(order[2]);
    }

    private static PreparedPhoto? LoadAndPreparePhoto(string packagePath, bool isFace)
    {
        ImageResult decoded;
        try
        {
            using var stream = FileSystem.OpenAppPackageFileAsync(packagePath).GetAwaiter().GetResult();
            decoded = ImageResult.FromStream(stream, ColorComponents.RedGreenBlue);
        }
        catch
        {
            return null;
        }

        var w = decoded.Width;
        var h = decoded.Height;
        var rgb = decoded.Data;

        // Estimate solid background color from the 4 corners.
        double bgR = 0, bgG = 0, bgB = 0;
        var bgCnt = 0;
        var cSize = Math.Min(12, Math.Min(w, h) / 4);
        void SampleCorner(int x0, int y0)
        {
            for (var y = y0; y < y0 + cSize; y++)
            for (var x = x0; x < x0 + cSize; x++)
            {
                var o = (y * w + x) * 3;
                bgR += rgb[o]; bgG += rgb[o + 1]; bgB += rgb[o + 2];
                bgCnt++;
            }
        }
        SampleCorner(0, 0);
        SampleCorner(w - cSize, 0);
        SampleCorner(0, h - cSize);
        SampleCorner(w - cSize, h - cSize);
        var bR = (float)(bgR / Math.Max(1, bgCnt));
        var bG = (float)(bgG / Math.Max(1, bgCnt));
        var bB = (float)(bgB / Math.Max(1, bgCnt));

        // Build foreground mask and erode 2px so background anti-aliasing never leaks during dilation.
        var fg = new bool[w * h];
        const float bgThreshSq = 15f * 15f;
        for (var i = 0; i < w * h; i++)
        {
            var o = i * 3;
            var dr = rgb[o] - bR;
            var dg = rgb[o + 1] - bG;
            var db = rgb[o + 2] - bB;
            fg[i] = (dr * dr + dg * dg + db * db) > bgThreshSq;
        }

        var eroded = new bool[w * h];
        for (var pass = 0; pass < 2; pass++)
        {
            var srcMask = pass == 0 ? fg : eroded;
            var dstMask = pass == 0 ? eroded : fg;
            Array.Clear(dstMask);
            for (var y = 1; y < h - 1; y++)
            {
                var row = y * w;
                for (var x = 1; x < w - 1; x++)
                {
                    var idx = row + x;
                    dstMask[idx] = srcMask[idx] && srcMask[idx - 1] && srcMask[idx + 1] && srcMask[idx - w] && srcMask[idx + w];
                }
            }
        }

        // Measure clean skin tone from central foreground pixels.
        double skR = 0, skG = 0, skB = 0;
        long skCnt = 0;
        var sx0 = (int)(w * (isFace ? 0.34f : 0.25f));
        var sx1 = (int)(w * (isFace ? 0.66f : 0.75f));
        var sy0 = (int)(h * (isFace ? 0.42f : 0.25f));
        var sy1 = (int)(h * (isFace ? 0.62f : 0.75f));
        for (var y = sy0; y < sy1; y += 2)
        {
            var row = y * w;
            for (var x = sx0; x < sx1; x += 2)
            {
                var idx = row + x;
                if (!fg[idx]) continue;
                var o = idx * 3;
                skR += rgb[o]; skG += rgb[o + 1]; skB += rgb[o + 2];
                skCnt++;
            }
        }
        var medianSkin = skCnt > 32
            ? new Vector3((float)(skR / skCnt), (float)(skG / skCnt), (float)(skB / skCnt))
            : new Vector3(218f, 158f, 126f);

        // Build soft foreground alpha mask (0 = background, 255 = foreground) so projections
        // landing in empty background gaps (e.g. between ear and neck) cleanly fall back to skin.
        var fgFloat = new float[w * h];
        for (var i = 0; i < w * h; i++)
            fgFloat[i] = fg[i] ? 1f : 0f;
        var fgBlur = SeparableBoxBlur(fgFloat, w, h, radius: 6);
        var fgAlpha = new byte[w * h];
        for (var i = 0; i < w * h; i++)
            fgAlpha[i] = (byte)Math.Clamp(fgBlur[i] * 255f, 0f, 255f);

        // Dilate foreground RGB outward 28px so grazing angles never sample the solid background color.
        var dilated = new byte[rgb.Length];
        Buffer.BlockCopy(rgb, 0, dilated, 0, rgb.Length);
        var validA = (bool[])fg.Clone();
        var validB = new bool[w * h];
        var nextRgb = new byte[rgb.Length];

        for (var iter = 0; iter < 28; iter++)
        {
            Buffer.BlockCopy(dilated, 0, nextRgb, 0, dilated.Length);
            Array.Copy(validA, validB, validA.Length);
            var changed = false;

            Parallel.For(1, h - 1, y =>
            {
                var row = y * w;
                for (var x = 1; x < w - 1; x++)
                {
                    var idx = row + x;
                    if (validA[idx]) continue;

                    int ar = 0, ag = 0, ab = 0, cnt = 0;
                    if (validA[idx - 1]) { var o = (idx - 1) * 3; ar += dilated[o]; ag += dilated[o + 1]; ab += dilated[o + 2]; cnt++; }
                    if (validA[idx + 1]) { var o = (idx + 1) * 3; ar += dilated[o]; ag += dilated[o + 1]; ab += dilated[o + 2]; cnt++; }
                    if (validA[idx - w]) { var o = (idx - w) * 3; ar += dilated[o]; ag += dilated[o + 1]; ab += dilated[o + 2]; cnt++; }
                    if (validA[idx + w]) { var o = (idx + w) * 3; ar += dilated[o]; ag += dilated[o + 1]; ab += dilated[o + 2]; cnt++; }
                    if (cnt > 0)
                    {
                        var o = idx * 3;
                        nextRgb[o] = (byte)(ar / cnt);
                        nextRgb[o + 1] = (byte)(ag / cnt);
                        nextRgb[o + 2] = (byte)(ab / cnt);
                        validB[idx] = true;
                        changed = true;
                    }
                }
            });

            (dilated, nextRgb) = (nextRgb, dilated);
            (validA, validB) = (validB, validA);
            if (!changed) break;
        }

        return new PreparedPhoto(w, h, dilated, fgAlpha, medianSkin);
    }

    private static Vector3 SampleTorsoSkinColor(LaboratoryCharacterTexture baseTex)
    {
        var w = baseTex.Width;
        var h = baseTex.Height;
        var px = baseTex.Pixels;
        double sr = 0, sg = 0, sb = 0;
        long cnt = 0;
        var x0 = (int)(w * 0.24f);
        var x1 = (int)(w * 0.50f);
        var y0 = (int)(h * 0.36f);
        var y1 = (int)(h * 0.64f);
        for (var y = y0; y < y1; y += 4)
        {
            var row = y * w * 4;
            for (var x = x0; x < x1; x += 4)
            {
                var o = row + x * 4;
                sr += px[o]; sg += px[o + 1]; sb += px[o + 2];
                cnt++;
            }
        }
        return cnt > 16
            ? new Vector3((float)(sr / cnt), (float)(sg / cnt), (float)(sb / cnt))
            : new Vector3(220f, 175f, 145f);
    }

    private static void ComputeToneScale(Vector3 targetBodySkin, Vector3 refPhotoSkin, out Vector3 toneScale, out bool isDarkSkin)
    {
        var baseLum = 0.299f * targetBodySkin.X + 0.587f * targetBodySkin.Y + 0.114f * targetBodySkin.Z;
        var packLum = MathF.Max(1f, 0.299f * refPhotoSkin.X + 0.587f * refPhotoSkin.Y + 0.114f * refPhotoSkin.Z);
        isDarkSkin = (baseLum / packLum) < 0.78f;
        var strength = isDarkSkin ? 0.94f : 0.60f;

        var rr = Math.Clamp(targetBodySkin.X / MathF.Max(1f, refPhotoSkin.X), 0.30f, 1.35f);
        var rg = Math.Clamp(targetBodySkin.Y / MathF.Max(1f, refPhotoSkin.Y), 0.28f, 1.35f);
        var rb = Math.Clamp(targetBodySkin.Z / MathF.Max(1f, refPhotoSkin.Z), 0.26f, 1.35f);
        toneScale = new Vector3(
            1f + (rr - 1f) * strength,
            1f + (rg - 1f) * strength,
            1f + (rb - 1f) * strength);
    }

    private static Vector3 ComputeHarmonizedTone(Vector3 targetBodySkin, Vector3 partSkin, Vector3 faceToneScale, bool isDarkSkin, float strength)
    {
        var rr = Math.Clamp(targetBodySkin.X / MathF.Max(1f, partSkin.X), 0.30f, 1.35f);
        var rg = Math.Clamp(targetBodySkin.Y / MathF.Max(1f, partSkin.Y), 0.28f, 1.35f);
        var rb = Math.Clamp(targetBodySkin.Z / MathF.Max(1f, partSkin.Z), 0.26f, 1.35f);
        var s = isDarkSkin ? 0.94f : strength;
        return new Vector3(
            1f + (rr - 1f) * s,
            1f + (rg - 1f) * s,
            1f + (rb - 1f) * s);
    }

    private static byte[] ProjectSingleViewToUv(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw sub,
        PreparedPhoto photo,
        OrthoCamera cam,
        int width,
        int height,
        Vector3 toneScale,
        bool isDarkSkin,
        Vector3 refSkin,
        bool mirrorNegX,
        out bool[] validMask,
        out Vector3[] posMap,
        out Vector3[] nrmMap)
    {
        RasterizeGeometryToUv(sub, width, height, out posMap, out nrmMap, out validMask);

        var baseColor = Vector3.Clamp(refSkin * toneScale, Vector3.Zero, new Vector3(255f));
        var pixels = new byte[width * height * 4];
        var pm = posMap;
        var nm = nrmMap;
        var vm = validMask;
        var pw = photo.Width;
        var ph = photo.Height;
        var prgb = photo.Rgb;

        Parallel.For(0, height, y =>
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var o = idx * 4;
                if (!vm[idx])
                {
                    pixels[o] = (byte)baseColor.X;
                    pixels[o + 1] = (byte)baseColor.Y;
                    pixels[o + 2] = (byte)baseColor.Z;
                    pixels[o + 3] = 255;
                    continue;
                }

                var p = pm[idx];
                var n = nm[idx];
                if (mirrorNegX && p.X < 0f)
                {
                    p.X = -p.X;
                    n.X = -n.X;
                }

                var rel = p - cam.Origin;
                var pu = Vector3.Dot(rel, cam.AxisU);
                var pv = Vector3.Dot(rel, cam.AxisV);
                var nd = Vector3.Dot(n, cam.AxisD);

                var sx = (pu / cam.HalfExtent * 0.5f + 0.5f) * (pw - 1);
                var sy = (0.5f - pv / cam.HalfExtent * 0.5f) * (ph - 1);

                var edgeMargin = MathF.Min(MathF.Min(sx, (pw - 1) - sx), MathF.Min(sy, (ph - 1) - sy));
                var edgeFade = Smoothstep(4f, 44f, edgeMargin);
                var fgConf = SampleBilinearByte(photo.FgAlpha, pw, ph, sx, sy) * (1f / 255f);
                var wProj = Smoothstep(-0.12f, 0.34f, nd) * edgeFade * fgConf;

                // Subtle organic skin variation for back of head / neck sides.
                var mottle = (((x * 197 + y * 353) & 31) - 15.5f) * 0.14f;
                var col = baseColor + new Vector3(mottle, mottle * 0.85f, mottle * 0.75f);

                if (wProj > 0.002f)
                {
                    var sample = SampleBilinearRgb(prgb, pw, ph, sx, sy) * toneScale;
                    col = Vector3.Lerp(col, sample, wProj);
                }

                pixels[o] = (byte)Math.Clamp(col.X, 0f, 255f);
                pixels[o + 1] = (byte)Math.Clamp(col.Y, 0f, 255f);
                pixels[o + 2] = (byte)Math.Clamp(col.Z, 0f, 255f);
                pixels[o + 3] = 255;
            }
        });

        DilateRgbaSeams(pixels, validMask, width, height, passes: 8);
        return pixels;
    }

    private static byte[] ProjectDualViewToUv(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw sub,
        PreparedPhoto? viewA,
        OrthoCamera camA,
        Vector3 toneA,
        PreparedPhoto? viewB,
        OrthoCamera camB,
        Vector3 toneB,
        int width,
        int height,
        bool isDarkSkin,
        Vector3 refSkin,
        bool mirrorNegX,
        out bool[] validMask,
        out Vector3[] posMap,
        out Vector3[] nrmMap)
    {
        RasterizeGeometryToUv(sub, width, height, out posMap, out nrmMap, out validMask);

        var baseColor = Vector3.Clamp(refSkin * toneA, Vector3.Zero, new Vector3(255f));
        var refLum = 0.299f * refSkin.X + 0.587f * refSkin.Y + 0.114f * refSkin.Z;
        var pixels = new byte[width * height * 4];
        var pm = posMap;
        var nm = nrmMap;
        var vm = validMask;

        Parallel.For(0, height, y =>
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var o = idx * 4;
                if (!vm[idx])
                {
                    pixels[o] = (byte)baseColor.X;
                    pixels[o + 1] = (byte)baseColor.Y;
                    pixels[o + 2] = (byte)baseColor.Z;
                    pixels[o + 3] = 255;
                    continue;
                }

                var p = pm[idx];
                var n = nm[idx];
                if (mirrorNegX && p.X < 0f)
                {
                    p.X = -p.X;
                    n.X = -n.X;
                }

                var acc = Vector3.Zero;
                var wSum = 0f;

                if (viewA != null)
                {
                    var rel = p - camA.Origin;
                    var sx = (Vector3.Dot(rel, camA.AxisU) / camA.HalfExtent * 0.5f + 0.5f) * (viewA.Width - 1);
                    var sy = (0.5f - Vector3.Dot(rel, camA.AxisV) / camA.HalfExtent * 0.5f) * (viewA.Height - 1);
                    var margin = MathF.Min(MathF.Min(sx, (viewA.Width - 1) - sx), MathF.Min(sy, (viewA.Height - 1) - sy));
                    var w = Smoothstep(-0.18f, 0.35f, Vector3.Dot(n, camA.AxisD)) * Smoothstep(2f, 32f, margin);
                    if (w > 0.002f)
                    {
                        var raw = SampleBilinearRgb(viewA.Rgb, viewA.Width, viewA.Height, sx, sy);
                        var sc = toneA;
                        if (isDarkSkin)
                            sc = ApplyDarkSkinPalmNailLift(raw, sc, refLum);
                        acc += raw * sc * w;
                        wSum += w;
                    }
                }

                if (viewB != null)
                {
                    var rel = p - camB.Origin;
                    var sx = (Vector3.Dot(rel, camB.AxisU) / camB.HalfExtent * 0.5f + 0.5f) * (viewB.Width - 1);
                    var sy = (0.5f - Vector3.Dot(rel, camB.AxisV) / camB.HalfExtent * 0.5f) * (viewB.Height - 1);
                    var margin = MathF.Min(MathF.Min(sx, (viewB.Width - 1) - sx), MathF.Min(sy, (viewB.Height - 1) - sy));
                    var w = Smoothstep(-0.18f, 0.35f, Vector3.Dot(n, camB.AxisD)) * Smoothstep(2f, 32f, margin);
                    if (w > 0.002f)
                    {
                        var raw = SampleBilinearRgb(viewB.Rgb, viewB.Width, viewB.Height, sx, sy);
                        var sc = toneB;
                        if (isDarkSkin)
                            sc = ApplyDarkSkinPalmNailLift(raw, sc, refLum);
                        acc += raw * sc * w;
                        wSum += w;
                    }
                }

                Vector3 col;
                if (wSum > 0.02f)
                {
                    var proj = acc / wSum;
                    var conf = Math.Clamp(wSum, 0f, 1f);
                    col = Vector3.Lerp(baseColor, proj, conf);
                }
                else
                {
                    col = baseColor;
                }

                pixels[o] = (byte)Math.Clamp(col.X, 0f, 255f);
                pixels[o + 1] = (byte)Math.Clamp(col.Y, 0f, 255f);
                pixels[o + 2] = (byte)Math.Clamp(col.Z, 0f, 255f);
                pixels[o + 3] = 255;
            }
        });

        DilateRgbaSeams(pixels, validMask, width, height, passes: 8);
        return pixels;
    }

    private static Vector3 ApplyDarkSkinPalmNailLift(Vector3 rawRgb, Vector3 baseScale, float refLum)
    {
        var lum = 0.299f * rawRgb.X + 0.587f * rawRgb.Y + 0.114f * rawRgb.Z;
        var lift = Math.Clamp((lum - refLum * 0.94f) / MathF.Max(1f, refLum * 0.26f), 0f, 1f);
        if (lift <= 0.01f)
            return baseScale;

        var boost = 1f + lift * 0.36f;
        return new Vector3(
            MathF.Min(1f, baseScale.X * boost),
            MathF.Min(1f, baseScale.Y * boost),
            MathF.Min(1f, baseScale.Z * boost));
    }

    private static LaboratoryCharacterTexture PatchBodyCollarFromFace(
        LaboratoryCharacterTexture baseTex,
        LaboratoryCharacterModel.SkinnedPrimitiveRaw bodyPrimitive,
        List<uint> bodyTris,
        PreparedPhoto facePhoto,
        OrthoCamera faceCam,
        Vector3 toneScale,
        Vector3 refSkin)
    {
        // Only rasterize neck V-collar triangles (uv in [0.23..0.53] x [0.80..0.98]) directly onto a copy of baseTex.
        var w = baseTex.Width;
        var h = baseTex.Height;
        var outPixels = new byte[baseTex.Pixels.Length];
        Buffer.BlockCopy(baseTex.Pixels, 0, outPixels, 0, outPixels.Length);

        var pos = bodyPrimitive.Positions;
        var nrm = bodyPrimitive.Normals;
        var uvs = bodyPrimitive.TextureCoordinates;
        var pw = facePhoto.Width;
        var ph = facePhoto.Height;
        var prgb = facePhoto.Rgb;

        for (var i = 0; i < bodyTris.Count; i += 3)
        {
            var i0 = bodyTris[i];
            var i1 = bodyTris[i + 1];
            var i2 = bodyTris[i + 2];
            var uv0 = uvs[i0];
            var uv1 = uvs[i1];
            var uv2 = uvs[i2];

            // Fast reject triangles outside neck V-collar UV region.
            if (uv0.Y < 0.78f && uv1.Y < 0.78f && uv2.Y < 0.78f)
                continue;
            if (uv0.X < 0.20f || uv0.X > 0.56f)
                continue;

            var x0 = uv0.X * (w - 1); var y0 = uv0.Y * (h - 1);
            var x1 = uv1.X * (w - 1); var y1 = uv1.Y * (h - 1);
            var x2 = uv2.X * (w - 1); var y2 = uv2.Y * (h - 1);

            var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
            var maxX = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
            var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
            var maxY = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));
            var area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
            if (MathF.Abs(area) < 1e-6f) continue;
            var invArea = 1f / area;

            var p0 = pos[i0]; var p1 = pos[i1]; var p2 = pos[i2];
            var n0 = nrm[i0]; var n1 = nrm[i1]; var n2 = nrm[i2];

            for (var py = minY; py <= maxY; py++)
            {
                var gy = py + 0.5f;
                var row = py * w * 4;
                for (var px = minX; px <= maxX; px++)
                {
                    var gx = px + 0.5f;
                    var w0 = ((x1 - gx) * (y2 - gy) - (x2 - gx) * (y1 - gy)) * invArea;
                    var w1 = ((x2 - gx) * (y0 - gy) - (x0 - gx) * (y2 - gy)) * invArea;
                    var w2 = 1f - w0 - w1;
                    if (w0 < -1e-3f || w1 < -1e-3f || w2 < -1e-3f) continue;

                    var p = p0 * w0 + p1 * w1 + p2 * w2;
                    var n = Vector3.Normalize(n0 * w0 + n1 * w1 + n2 * w2);
                    var rel = p - faceCam.Origin;
                    var sx = (Vector3.Dot(rel, faceCam.AxisU) / faceCam.HalfExtent * 0.5f + 0.5f) * (pw - 1);
                    var sy = (0.5f - Vector3.Dot(rel, faceCam.AxisV) / faceCam.HalfExtent * 0.5f) * (ph - 1);
                    var margin = MathF.Min(MathF.Min(sx, (pw - 1) - sx), MathF.Min(sy, (ph - 1) - sy));
                    var fgConf = SampleBilinearByte(facePhoto.FgAlpha, pw, ph, sx, sy) * (1f / 255f);
                    var blend = Smoothstep(0.05f, 0.42f, Vector3.Dot(n, faceCam.AxisD)) * Smoothstep(4f, 48f, margin) * fgConf;
                    if (blend <= 0.01f) continue;

                    var sample = SampleBilinearRgb(prgb, pw, ph, sx, sy) * toneScale;
                    var o = row + px * 4;
                    var inv = 1f - blend;
                    outPixels[o] = (byte)Math.Clamp(outPixels[o] * inv + sample.X * blend, 0f, 255f);
                    outPixels[o + 1] = (byte)Math.Clamp(outPixels[o + 1] * inv + sample.Y * blend, 0f, 255f);
                    outPixels[o + 2] = (byte)Math.Clamp(outPixels[o + 2] * inv + sample.Z * blend, 0f, 255f);
                }
            }
        }

        return baseTex with { Pixels = outPixels };
    }

    private static void RasterizeGeometryToUv(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw sub,
        int width,
        int height,
        out Vector3[] posMap,
        out Vector3[] nrmMap,
        out bool[] validMask)
    {
        posMap = new Vector3[width * height];
        nrmMap = new Vector3[width * height];
        validMask = new bool[width * height];

        var pos = sub.Positions;
        var nrm = sub.Normals;
        var uvs = sub.TextureCoordinates;
        var idx = sub.Indices;
        var wm1 = width - 1;
        var hm1 = height - 1;

        for (var t = 0; t < idx.Length; t += 3)
        {
            var i0 = idx[t];
            var i1 = idx[t + 1];
            var i2 = idx[t + 2];

            var x0 = uvs[i0].X * wm1; var y0 = uvs[i0].Y * hm1;
            var x1 = uvs[i1].X * wm1; var y1 = uvs[i1].Y * hm1;
            var x2 = uvs[i2].X * wm1; var y2 = uvs[i2].Y * hm1;

            var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
            var maxX = Math.Min(wm1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
            var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
            var maxY = Math.Min(hm1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));

            var area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
            if (MathF.Abs(area) < 1e-6f)
                continue;
            var invArea = 1f / area;

            var p0 = pos[i0]; var p1 = pos[i1]; var p2 = pos[i2];
            var n0 = nrm[i0]; var n1 = nrm[i1]; var n2 = nrm[i2];

            for (var py = minY; py <= maxY; py++)
            {
                var gy = py + 0.5f;
                var row = py * width;
                for (var px = minX; px <= maxX; px++)
                {
                    var gx = px + 0.5f;
                    var w0 = ((x1 - gx) * (y2 - gy) - (x2 - gx) * (y1 - gy)) * invArea;
                    var w1 = ((x2 - gx) * (y0 - gy) - (x0 - gx) * (y2 - gy)) * invArea;
                    var w2 = 1f - w0 - w1;
                    if (w0 < -1e-3f || w1 < -1e-3f || w2 < -1e-3f)
                        continue;

                    var cell = row + px;
                    posMap[cell] = p0 * w0 + p1 * w1 + p2 * w2;
                    var n = n0 * w0 + n1 * w1 + n2 * w2;
                    var lenSq = n.LengthSquared();
                    nrmMap[cell] = lenSq > 1e-10f ? n / MathF.Sqrt(lenSq) : Vector3.UnitY;
                    validMask[cell] = true;
                }
            }
        }
    }

    private static LaboratoryCharacterModel.SkinnedPrimitiveRaw CreateRegionPrimitive(
        LaboratoryCharacterModel.SkinnedPrimitiveRaw sub,
        string texBaseName,
        byte[] albedoPixels,
        bool[] validMask,
        Vector3[] posMap,
        Vector3[] nrmMap,
        int width,
        int height,
        BodyRegion region,
        SkinProfile profile,
        GraphicsQualitySettings quality,
        List<LaboratoryCharacterTexture> textureList)
    {
        var albedoName = $"{texBaseName}_albedo";
        textureList.Add(new LaboratoryCharacterTexture(albedoName, width, height, albedoPixels, HasTransparency: false));

        string? normalName = null;
        string? mrName = null;
        string? aoName = null;
        var normalScale = 1.0f;
        var roughnessFactor = 0.52f;
        var aoStrength = 1.0f;

        if (quality.UseNormalMaps || quality.UsePbrMaps)
        {
            SynthesizePbrMaps(
                albedoPixels,
                validMask,
                posMap,
                nrmMap,
                width,
                height,
                region,
                profile,
                quality.UseNormalMaps,
                quality.UsePbrMaps,
                out var normalPixels,
                out var mrPixels,
                out var aoPixels);

            if (normalPixels != null)
            {
                normalName = $"{texBaseName}_normal";
                normalScale = profile == SkinProfile.Male ? 0.92f : 0.78f;
                textureList.Add(new LaboratoryCharacterTexture(normalName, width, height, normalPixels, HasTransparency: false));
            }
            if (mrPixels != null)
            {
                mrName = $"{texBaseName}_mr";
                roughnessFactor = 1.0f; // Shaders multiply uRoughness * mrSample.g
                textureList.Add(new LaboratoryCharacterTexture(mrName, width, height, mrPixels, HasTransparency: false));
            }
            if (aoPixels != null)
            {
                aoName = $"{texBaseName}_ao";
                aoStrength = 0.65f;
                textureList.Add(new LaboratoryCharacterTexture(aoName, width, height, aoPixels, HasTransparency: false));
            }
        }

        return sub with
        {
            Texture = albedoName,
            NormalTexture = normalName,
            NormalScale = normalScale,
            MetallicRoughnessTexture = mrName,
            RoughnessFactor = roughnessFactor,
            MetallicFactor = 0.0f,
            OcclusionTexture = aoName,
            OcclusionStrength = aoStrength,
            SurfaceKind = LaboratorySurfaceKind.Skin
        };
    }

    private static void SynthesizePbrMaps(
        byte[] albedoRgba,
        bool[] validMask,
        Vector3[] posMap,
        Vector3[] nrmMap,
        int width,
        int height,
        BodyRegion region,
        SkinProfile profile,
        bool makeNormal,
        bool makePbr,
        out byte[]? normalRgba,
        out byte[]? mrRgba,
        out byte[]? aoRgba)
    {
        var count = width * height;
        var lum = new float[count];
        Parallel.For(0, height, y =>
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = row + x;
                var o = idx * 4;
                lum[idx] = (0.299f * albedoRgba[o] + 0.587f * albedoRgba[o + 1] + 0.114f * albedoRgba[o + 2]) * (1f / 255f);
            }
        });

        var blurFine = SeparableBoxBlur(lum, width, height, radius: 1);
        var blurMed = SeparableBoxBlur(lum, width, height, radius: 4);
        var blurBroad = SeparableBoxBlur(lum, width, height, radius: 10);

        if (makeNormal)
        {
            var heightField = new float[count];
            var poreAmp = profile == SkinProfile.Male ? 0.012f : 0.008f;
            Parallel.For(0, height, y =>
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x;
                    var hpFine = Math.Clamp(lum[idx] - blurFine[idx], -0.08f, 0.08f);
                    var hpMed = Math.Clamp(blurFine[idx] - blurMed[idx], -0.10f, 0.10f);
                    // Deterministic organic micro-pore hash.
                    var hVal = (uint)(x * 374761393 + y * 668265263);
                    hVal = (hVal ^ (hVal >> 13)) * 1274126177u;
                    var pore = (((hVal >> 16) & 0xFF) * (1f / 255f) - 0.5f) * poreAmp;
                    heightField[idx] = hpFine * 1.25f + hpMed * 0.72f + pore;
                }
            });

            var normal = new byte[count * 4];
            var strength = profile == SkinProfile.Male ? 4.4f : 3.5f;
            Parallel.For(0, height, y =>
            {
                var ym = Math.Max(0, y - 1);
                var yp = Math.Min(height - 1, y + 1);
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var xm = Math.Max(0, x - 1);
                    var xp = Math.Min(width - 1, x + 1);
                    var gx = (heightField[row + xp] - heightField[row + xm]) * 0.5f;
                    var gy = (heightField[yp * width + x] - heightField[ym * width + x]) * 0.5f;
                    var nx = -gx * strength;
                    var ny = -gy * strength;
                    var nz = 1f;
                    var inv = 1f / MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                    var o = (row + x) * 4;
                    normal[o] = (byte)Math.Clamp((nx * inv * 0.5f + 0.5f) * 255f, 0f, 255f);
                    normal[o + 1] = (byte)Math.Clamp((ny * inv * 0.5f + 0.5f) * 255f, 0f, 255f);
                    normal[o + 2] = (byte)Math.Clamp((nz * inv * 0.5f + 0.5f) * 255f, 0f, 255f);
                    normal[o + 3] = 255;
                }
            });
            normalRgba = normal;
        }
        else
        {
            normalRgba = null;
        }

        if (makePbr)
        {
            var mr = new byte[count * 4];
            var ao = new byte[count * 4];
            var baseRough = profile == SkinProfile.Male ? 0.51f : 0.47f;
            var lipRough = profile == SkinProfile.Female ? 0.31f : 0.36f;

            // Find vertical top of head for anatomical T-zone / lip roughness hints on Head tile.
            var maxY = 1.75f;
            if (region == BodyRegion.Head)
            {
                maxY = float.NegativeInfinity;
                for (var i = 0; i < count; i++)
                {
                    if (validMask[i] && posMap[i].Y > maxY)
                        maxY = posMap[i].Y;
                }
                if (!float.IsFinite(maxY)) maxY = 1.75f;
            }

            Parallel.For(0, height, y =>
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x;
                    var o = idx * 4;
                    var r = baseRough;

                    if (validMask[idx])
                    {
                        var p = posMap[idx];
                        var n = nrmMap[idx];

                        if (region == BodyRegion.Head)
                        {
                            // Subtle oilier sheen on T-zone (nose bridge, forehead center, cheekbones).
                            if (MathF.Abs(p.X) < 0.052f && n.Z > 0.45f && p.Y > maxY - 0.19f && p.Y < maxY - 0.05f)
                                r -= 0.07f;

                            // Hydrated semi-glossy lips.
                            var redness = (albedoRgba[o] - 0.5f * (albedoRgba[o + 1] + albedoRgba[o + 2])) * (1f / 255f);
                            if (MathF.Abs(p.X) < 0.040f && n.Z > 0.55f && p.Y > maxY - 0.21f && p.Y < maxY - 0.14f && redness > 0.10f)
                                r = lipRough;
                        }
                        else if (region is BodyRegion.Hands or BodyRegion.Feet)
                        {
                            // Crisp glossy fingernails & toenails vs. drier matte palms & soles.
                            if (n.Y > 0.15f && (lum[idx] - blurBroad[idx]) > 0.032f)
                                r = 0.22f;
                            else if (n.Y < -0.25f)
                                r += 0.09f;
                        }
                    }

                    var hpFine = Math.Clamp(lum[idx] - blurFine[idx], -0.06f, 0.06f);
                    r = Math.Clamp(r - hpFine * 0.45f, 0.18f, 0.78f);

                    // glTF MetallicRoughness: G = roughness, B = metallic (0).
                    mr[o] = 255;
                    mr[o + 1] = (byte)(r * 255f);
                    mr[o + 2] = 0;
                    mr[o + 3] = 255;

                    // Micro-cavity AO for nostrils, eyelids, lip creases, finger & toe gaps.
                    var cavity = Math.Clamp((blurBroad[idx] - lum[idx]) * 2.1f, 0f, 0.40f);
                    var aoByte = (byte)Math.Clamp((1f - cavity * 0.72f) * 255f, 145f, 255f);
                    ao[o] = aoByte;
                    ao[o + 1] = aoByte;
                    ao[o + 2] = aoByte;
                    ao[o + 3] = 255;
                }
            });

            mrRgba = mr;
            aoRgba = ao;
        }
        else
        {
            mrRgba = null;
            aoRgba = null;
        }
    }

    private static float[] SeparableBoxBlur(float[] src, int width, int height, int radius)
    {
        var tmp = new float[src.Length];
        var dst = new float[src.Length];
        var invSpan = 1f / (2 * radius + 1);

        Parallel.For(0, height, y =>
        {
            var row = y * width;
            float sum = 0f;
            for (var dx = -radius; dx <= radius; dx++)
                sum += src[row + Math.Clamp(dx, 0, width - 1)];
            tmp[row] = sum * invSpan;
            for (var x = 1; x < width; x++)
            {
                var rem = Math.Clamp(x - radius - 1, 0, width - 1);
                var add = Math.Clamp(x + radius, 0, width - 1);
                sum += src[row + add] - src[row + rem];
                tmp[row + x] = sum * invSpan;
            }
        });

        Parallel.For(0, width, x =>
        {
            float sum = 0f;
            for (var dy = -radius; dy <= radius; dy++)
                sum += tmp[Math.Clamp(dy, 0, height - 1) * width + x];
            dst[x] = sum * invSpan;
            for (var y = 1; y < height; y++)
            {
                var rem = Math.Clamp(y - radius - 1, 0, height - 1);
                var add = Math.Clamp(y + radius, 0, height - 1);
                sum += tmp[add * width + x] - tmp[rem * width + x];
                dst[y * width + x] = sum * invSpan;
            }
        });

        return dst;
    }

    private static void DilateRgbaSeams(byte[] rgba, bool[] valid, int width, int height, int passes)
    {
        var validA = (bool[])valid.Clone();
        var validB = new bool[valid.Length];
        var next = new byte[rgba.Length];

        for (var p = 0; p < passes; p++)
        {
            Buffer.BlockCopy(rgba, 0, next, 0, rgba.Length);
            Array.Copy(validA, validB, validA.Length);
            var changed = false;

            Parallel.For(1, height - 1, y =>
            {
                var row = y * width;
                for (var x = 1; x < width - 1; x++)
                {
                    var idx = row + x;
                    if (validA[idx]) continue;

                    int ar = 0, ag = 0, ab = 0, cnt = 0;
                    if (validA[idx - 1]) { var o = (idx - 1) * 4; ar += rgba[o]; ag += rgba[o + 1]; ab += rgba[o + 2]; cnt++; }
                    if (validA[idx + 1]) { var o = (idx + 1) * 4; ar += rgba[o]; ag += rgba[o + 1]; ab += rgba[o + 2]; cnt++; }
                    if (validA[idx - width]) { var o = (idx - width) * 4; ar += rgba[o]; ag += rgba[o + 1]; ab += rgba[o + 2]; cnt++; }
                    if (validA[idx + width]) { var o = (idx + width) * 4; ar += rgba[o]; ag += rgba[o + 1]; ab += rgba[o + 2]; cnt++; }
                    if (cnt > 0)
                    {
                        var o = idx * 4;
                        next[o] = (byte)(ar / cnt);
                        next[o + 1] = (byte)(ag / cnt);
                        next[o + 2] = (byte)(ab / cnt);
                        next[o + 3] = 255;
                        validB[idx] = true;
                        changed = true;
                    }
                }
            });

            Buffer.BlockCopy(next, 0, rgba, 0, rgba.Length);
            (validA, validB) = (validB, validA);
            if (!changed) break;
        }
    }

    private static Vector3 SampleBilinearRgb(byte[] rgb, int width, int height, float sx, float sy)
    {
        var x = Math.Clamp(sx, 0f, width - 1.001f);
        var y = Math.Clamp(sy, 0f, height - 1.001f);
        var x0 = (int)x;
        var y0 = (int)y;
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        var fx = x - x0;
        var fy = y - y0;
        var fx0 = 1f - fx;
        var fy0 = 1f - fy;

        var o00 = (y0 * width + x0) * 3;
        var o10 = (y0 * width + x1) * 3;
        var o01 = (y1 * width + x0) * 3;
        var o11 = (y1 * width + x1) * 3;

        var w00 = fx0 * fy0;
        var w10 = fx * fy0;
        var w01 = fx0 * fy;
        var w11 = fx * fy;

        return new Vector3(
            rgb[o00] * w00 + rgb[o10] * w10 + rgb[o01] * w01 + rgb[o11] * w11,
            rgb[o00 + 1] * w00 + rgb[o10 + 1] * w10 + rgb[o01 + 1] * w01 + rgb[o11 + 1] * w11,
            rgb[o00 + 2] * w00 + rgb[o10 + 2] * w10 + rgb[o01 + 2] * w01 + rgb[o11 + 2] * w11);
    }

    private static float SampleBilinearByte(byte[] data, int width, int height, float sx, float sy)
    {
        var x = Math.Clamp(sx, 0f, width - 1.001f);
        var y = Math.Clamp(sy, 0f, height - 1.001f);
        var x0 = (int)x;
        var y0 = (int)y;
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        var fx = x - x0;
        var fy = y - y0;
        var fx0 = 1f - fx;
        var fy0 = 1f - fy;

        return data[y0 * width + x0] * (fx0 * fy0)
             + data[y0 * width + x1] * (fx * fy0)
             + data[y1 * width + x0] * (fx0 * fy)
             + data[y1 * width + x1] * (fx * fy);
    }

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / MathF.Max(edge1 - edge0, 1e-6f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float FindMaxY(Vector3[] positions)
    {
        var max = float.NegativeInfinity;
        for (var i = 0; i < positions.Length; i++)
        {
            if (positions[i].Y > max)
                max = positions[i].Y;
        }
        return float.IsFinite(max) ? max : 1.75f;
    }
}
