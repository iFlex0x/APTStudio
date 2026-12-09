// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AptStudio.Core.Games;
using AptStudio.Core.Meshes;
using AptStudio.Core.Skeletons;
using AptStudio.Core.Skins;

namespace AptStudio.Core.Export;

public enum ModelExportMode
{
    GeometryOnly,
    Textured,
    Rigged,
    RiggedTextured,
}

public sealed record ModelExportProgress(string Phase, int Completed, int Total);

/// <summary>
/// An unresolved binding writes a neutral fallback and marks the export incomplete.
/// </summary>
public sealed record GlbMaterial(
    string Name,
    byte[]? BaseColorPng = null,
    Vector4? BaseColorFactor = null,
    bool Transparent = false,
    bool DoubleSided = true,
    bool IsResolved = true,
    byte[]? NormalPng = null,
    byte[]? MetallicRoughnessPng = null,
    byte[]? OcclusionPng = null,
    byte[]? EmissivePng = null,
    float MetallicFactor = 0f,
    float RoughnessFactor = 1f,
    float NormalScale = 1f,
    float OcclusionStrength = 1f,
    Vector3? EmissiveFactor = null,
    string? AlphaMode = null,
    float? AlphaCutoff = null,
    bool Omit = false);

/// <summary>
/// Materials are indexed by draw, with a neutral fallback for missing entries.
/// OmittedDraws suppresses individual draw indices before material lookup.
/// Vertex colors are preserved as a custom attribute.
/// </summary>
public sealed record GlbPart(
    string Name,
    MeshSurface Surface,
    IReadOnlyList<GlbMaterial> Materials,
    SkinWeightBuffer? Weights = null,
    IReadOnlyList<Vector4>? VertexColors = null,
    IReadOnlySet<int>? OmittedDraws = null);

/// <summary>
/// glTF joint indices follow skeleton bone order.
/// </summary>
public sealed record GlbSkeleton(
    string Name,
    IReadOnlyList<SkeletonBone> Bones,
    IReadOnlyList<Matrix4x4> BindInverses,
    IReadOnlyList<int> SlotToBone);

public sealed record GlbExportResult(
    ModelExportMode Mode,
    int Parts,
    int Draws,
    int Vertices,
    int Triangles,
    int Materials,
    int Textures,
    int Joints,
    long Bytes,
    bool IsComplete,
    IReadOnlyList<string> Diagnostics);

public static class GlbExporter
{
    private const uint GlbMagic = 0x46546C67;
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinChunk = 0x004E4942;
    private const uint Float = 5126;
    private const uint UnsignedByte = 5121;
    private const uint UnsignedShort = 5123;
    private const uint UnsignedInt = 5125;
    private const int ArrayBuffer = 34962;
    private const int ElementArrayBuffer = 34963;

    /// <summary>
    /// Static modes ignore skin data. Rigged modes require a skeleton and weights.
    /// Invalid geometry or missing rig data fails before publication.
    /// </summary>
    public static GlbExportResult Write(
        IReadOnlyList<GlbPart> parts,
        GlbSkeleton? skeleton,
        ModelExportMode mode,
        OutputDestination destination,
        IProgress<ModelExportProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Func<IDisposable?>? beforeMove = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(destination);
        if (parts.Count == 0)
        {
            throw new ArgumentException("At least one part is required.", nameof(parts));
        }

        bool rigged = mode is ModelExportMode.Rigged or ModelExportMode.RiggedTextured;
        if (rigged && skeleton is null)
        {
            throw new InvalidDataException(
                "Rigged export requires an authoritative skeleton; static export was not requested.");
        }

        if (rigged)
        {
            foreach (GlbPart part in parts)
            {
                if (part.Weights is null)
                {
                    throw new InvalidDataException(
                        $"{part.Name}: rigged export requires skin weights.");
                }
            }
        }

        Builder builder = new(
            rigged ? skeleton : null,
            mode is ModelExportMode.Textured or ModelExportMode.RiggedTextured,
            cancellationToken);
        List<string> diagnostics = new();
        for (int index = 0; index < parts.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            builder.AddPart(parts[index], diagnostics);
            progress?.Report(new ModelExportProgress("parts", index + 1, parts.Count));
        }

        if (builder.Parts == 0)
        {
            throw new InvalidDataException("No exportable parts were produced.");
        }

        progress?.Report(new ModelExportProgress("writing", 0, 1));
        BuiltGlb glb = builder.Build(diagnostics);
        destination.WriteStream(
            stream => glb.WriteTo(stream, cancellationToken),
            cancellationToken: cancellationToken,
            beforeMove: beforeMove);
        return new GlbExportResult(
            mode,
            builder.Parts,
            builder.Draws,
            builder.Vertices,
            builder.Triangles,
            builder.MaterialCount,
            builder.TextureCount,
            rigged ? skeleton!.Bones.Count : 0,
            glb.TotalBytes,
            builder.IsComplete,
            diagnostics);
    }

    private sealed class Builder
    {
        private readonly MemoryStream _binary = new();
        private readonly List<JsonObject> _bufferViews = new();
        private readonly List<JsonObject> _accessors = new();
        private readonly List<JsonObject> _materials = new();
        private readonly List<JsonObject> _images = new();
        private readonly List<JsonObject> _textures = new();
        private readonly List<JsonObject> _meshes = new();
        private readonly List<JsonObject> _nodes = new();
        private readonly List<JsonObject> _skins = new();
        private readonly List<int> _sceneNodes = new();
        private readonly Dictionary<string, int> _materialByContent = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _textureByHash = new(StringComparer.Ordinal);
        private readonly GlbSkeleton? _skeleton;
        private readonly bool _includeMaterials;
        private readonly bool _includeSkin;
        private readonly CancellationToken _cancellationToken;
        private readonly int[] _jointNodes;
        private readonly int _skinIndex = -1;

        internal int Parts { get; private set; }

        internal int Draws { get; private set; }

        internal int Vertices { get; private set; }

        internal int Triangles { get; private set; }

        internal int MaterialCount => _materials.Count;

        internal int TextureCount => _textures.Count;

        internal bool IsComplete { get; private set; } = true;

        internal Builder(
            GlbSkeleton? skeleton,
            bool includeMaterials,
            CancellationToken cancellationToken)
        {
            _skeleton = skeleton;
            _includeMaterials = includeMaterials;
            _includeSkin = skeleton is not null;
            _cancellationToken = cancellationToken;
            if (skeleton is null)
            {
                _jointNodes = [];
                return;
            }

            if (skeleton.Bones.Count == 0
                || skeleton.Bones.Count != skeleton.BindInverses.Count)
            {
                throw new InvalidDataException(
                    "skeleton bone and inverse-bind counts do not match.");
            }

            _jointNodes = new int[skeleton.Bones.Count];
            for (int index = 0; index < skeleton.Bones.Count; index++)
            {
                Matrix4x4 local = BindLocal(index);
                JsonObject node = new()
                {
                    ["name"] = $"bone_{index:000}_0x{skeleton.Bones[index].NameHash:X16}",
                };
                if (!IsDefaultMatrix(local))
                {
                    node["matrix"] = MatrixArray(local);
                }

                _jointNodes[index] = AddNode(node);
            }

            for (int index = 0; index < skeleton.Bones.Count; index++)
            {
                int parent = skeleton.Bones[index].ParentIndex;
                if (parent >= 0)
                {
                    JsonArray children = _nodes[parent]["children"] as JsonArray ?? new JsonArray();
                    children.Add(_jointNodes[index]);
                    _nodes[parent]["children"] = children;
                }
                else
                {
                    _sceneNodes.Add(_jointNodes[index]);
                }
            }

            int inverseBind = AddAccessor(
                AddBufferView(MatrixBytes(skeleton.BindInverses), target: null),
                Float,
                "MAT4",
                skeleton.BindInverses.Count);
            JsonArray joints = new();
            foreach (int node in _jointNodes)
            {
                joints.Add(node);
            }

            int root = -1;
            for (int index = 0; index < skeleton.Bones.Count; index++)
            {
                if (skeleton.Bones[index].ParentIndex < 0)
                {
                    root = _jointNodes[index];
                    break;
                }
            }

            JsonObject skin = new()
            {
                ["name"] = skeleton.Name,
                ["joints"] = joints,
                ["inverseBindMatrices"] = inverseBind,
            };
            if (root >= 0)
            {
                skin["skeleton"] = root;
            }

            _skinIndex = _skins.Count;
            _skins.Add(skin);
        }

        internal void AddPart(GlbPart part, List<string> diagnostics)
        {
            ArgumentNullException.ThrowIfNull(part);
            MeshSurface surface = part.Surface;
            bool hasTriangles = surface.Draws.Count > 0
                ? surface.Draws.Any(draw => draw.IndexCount > 0)
                : surface.Geometry.Indices.Length > 0;
            if (surface.Geometry.Positions.Length == 0
                || surface.Geometry.Indices.Length == 0
                || !hasTriangles)
            {
                IsComplete = false;
                diagnostics.Add($"{part.Name}: no triangles; part skipped.");
                return;
            }

            foreach (Vector3 vertex in surface.Geometry.Positions)
            {
                if (!float.IsFinite(vertex.X)
                    || !float.IsFinite(vertex.Y)
                    || !float.IsFinite(vertex.Z))
                {
                    throw new InvalidDataException($"{part.Name}: a position is not finite.");
                }
            }

            if (_includeMaterials)
            {
                if (surface.Uvs.Length != surface.Geometry.Positions.Length)
                {
                    throw new InvalidDataException(
                        $"{part.Name}: {surface.Uvs.Length} UVs for {surface.Geometry.Positions.Length} vertices.");
                }

                foreach (Vector2 uv in surface.Uvs)
                {
                    if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
                    {
                        throw new InvalidDataException($"{part.Name}: a UV is not finite.");
                    }
                }
            }

            if (_includeSkin && part.Weights is null)
            {
                throw new InvalidDataException($"{part.Name}: rigged part has no weights.");
            }

            if (_includeSkin
                && part.Weights is { } partWeights
                && partWeights.VertexCount != surface.Geometry.Positions.Length)
            {
                throw new InvalidDataException(
                    $"{part.Name}: {partWeights.VertexCount} weight vertices for "
                    + $"{surface.Geometry.Positions.Length} positions.");
            }

            int position = AddAccessor(
                AddBufferView(Vector3Bytes(surface.Geometry.Positions), ArrayBuffer),
                Float,
                "VEC3",
                surface.Geometry.Positions.Length,
                min: Vector3Min(surface.Geometry.Positions),
                max: Vector3Max(surface.Geometry.Positions));
            JsonObject attributes = new() { ["POSITION"] = position };
            if (surface.Geometry.Normals.Length == surface.Geometry.Positions.Length)
            {
                Vector3[]? normals = NormalizeNormals(surface.Geometry.Normals);
                if (normals is null)
                {
                    diagnostics.Add($"{part.Name}: a zero stored normal was omitted.");
                }
                else
                {
                    attributes["NORMAL"] = AddAccessor(
                        AddBufferView(Vector3Bytes(normals), ArrayBuffer),
                        Float,
                        "VEC3",
                        normals.Length);
                }
            }

            if (_includeMaterials)
            {
                attributes["TEXCOORD_0"] = AddAccessor(
                    AddBufferView(Vector2Bytes(surface.Uvs), ArrayBuffer),
                    Float,
                    "VEC2",
                    surface.Uvs.Length);
                if (surface.Geometry.Normals.Length == surface.Geometry.Positions.Length
                    && surface.Uvs.Length == surface.Geometry.Positions.Length)
                {
                    Vector4[]? tangents = BuildTangents(surface);
                    if (tangents is not null)
                    {
                        attributes["TANGENT"] = AddAccessor(
                            AddBufferView(Vector4Bytes(tangents), ArrayBuffer),
                            Float,
                            "VEC4",
                            tangents.Length);
                    }
                }
            }

            if (part.VertexColors is { Count: > 0 } partColors
                && partColors.Count != surface.Geometry.Positions.Length)
            {
                throw new InvalidDataException(
                    $"{part.Name}: {partColors.Count} vertex colors for "
                    + $"{surface.Geometry.Positions.Length} positions.");
            }

            if (part.VertexColors is { Count: > 0 } colors
                && colors.Count == surface.Geometry.Positions.Length
                && MeshSurface.ContainsNonSentinelColor(colors))
            {
                attributes["_APT_VERTEX_COLOR"] = AddAccessor(
                    AddBufferView(RawColorBytes(colors), ArrayBuffer),
                    UnsignedByte,
                    "VEC4",
                    colors.Count,
                    normalized: true);
            }

            if (_includeSkin && part.Weights is { } weights)
            {
                AddSkinAttributes(part.Name, weights, attributes);
            }

            IReadOnlyList<MeshDraw> draws = surface.Draws.Count > 0
                ? surface.Draws
                : [new MeshDraw(0, surface.Geometry.Indices.Length)];
            JsonArray primitives = new();
            for (int drawIndex = 0; drawIndex < draws.Count; drawIndex++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                MeshDraw draw = draws[drawIndex];
                if (draw.IndexOffset < 0
                    || draw.IndexCount < 0
                    || draw.IndexOffset > surface.Geometry.Indices.Length - draw.IndexCount
                    || draw.IndexCount % 3 != 0)
                {
                    throw new InvalidDataException(
                        $"{part.Name}: draw {drawIndex} range "
                        + $"({draw.IndexOffset}, {draw.IndexCount}) is invalid.");
                }

                if (draw.IndexCount == 0)
                {
                    IsComplete = false;
                    diagnostics.Add($"{part.Name}: draw {drawIndex} is empty; skipped.");
                    continue;
                }

                if (part.OmittedDraws?.Contains(drawIndex) == true)
                {
                    continue;
                }

                int[] source = surface.Geometry.Indices
                    .AsSpan(draw.IndexOffset, draw.IndexCount)
                    .ToArray();
                foreach (int vertexIndex in source)
                {
                    if ((uint)vertexIndex >= (uint)surface.Geometry.Positions.Length)
                    {
                        throw new InvalidDataException(
                            $"{part.Name}: draw {drawIndex} index {vertexIndex} is outside the vertex buffer.");
                    }
                }

                // Game faces wind clockwise relative to stored normals; glTF uses counter-clockwise winding.
                for (int triangle = 0; triangle + 2 < source.Length; triangle += 3)
                {
                    (source[triangle + 1], source[triangle + 2]) =
                        (source[triangle + 2], source[triangle + 1]);
                }

                GlbMaterial? material = null;
                if (_includeMaterials)
                {
                    material = drawIndex < part.Materials.Count
                        ? part.Materials[drawIndex]
                        : DefaultMaterial();
                    if (material.Omit)
                    {
                        continue;
                    }

                    if (!material.IsResolved)
                    {
                        IsComplete = false;
                        diagnostics.Add($"{part.Name}: draw {drawIndex} material is unresolved.");
                    }
                }

                int index = AddAccessor(
                    AddBufferView(IndexBytes(source), ElementArrayBuffer),
                    UnsignedInt,
                    "SCALAR",
                    source.Length);
                JsonObject primitive = new()
                {
                    ["attributes"] = (JsonObject)attributes.DeepClone(),
                    ["indices"] = index,
                    ["mode"] = 4,
                };
                if (material is not null)
                {
                    primitive["material"] = AddMaterial(material);
                }
                primitives.Add(primitive);
                Draws++;
                Triangles += source.Length / 3;
            }

            if (primitives.Count == 0)
            {
                IsComplete = false;
                diagnostics.Add($"{part.Name}: no draw produced a primitive; part skipped.");
                return;
            }

            JsonObject mesh = new()
            {
                ["name"] = part.Name,
                ["primitives"] = primitives,
            };
            int meshIndex = _meshes.Count;
            _meshes.Add(mesh);

            JsonObject node = new()
            {
                ["name"] = part.Name,
                ["mesh"] = meshIndex,
            };
            if (_includeSkin && _skinIndex >= 0)
            {
                node["skin"] = _skinIndex;
            }

            _sceneNodes.Add(AddNode(node));
            Vertices += surface.Geometry.Positions.Length;
            Parts++;
        }

        internal BuiltGlb Build(List<string> diagnostics)
        {
            JsonArray nodes = new();
            foreach (JsonObject node in _nodes)
            {
                nodes.Add(node);
            }

            JsonArray meshes = new();
            foreach (JsonObject mesh in _meshes)
            {
                meshes.Add(mesh);
            }

            JsonArray materials = new();
            foreach (JsonObject material in _materials)
            {
                materials.Add(material);
            }

            JsonArray accessors = new();
            foreach (JsonObject accessor in _accessors)
            {
                accessors.Add(accessor);
            }

            JsonArray bufferViews = new();
            foreach (JsonObject view in _bufferViews)
            {
                bufferViews.Add(view);
            }

            JsonArray sceneNodes = new();
            foreach (int node in _sceneNodes)
            {
                sceneNodes.Add(node);
            }

            JsonObject gltf = new()
            {
                ["asset"] = new JsonObject
                {
                    ["version"] = "2.0",
                    ["generator"] = "APTStudio",
                },
                ["scene"] = 0,
                ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = sceneNodes }),
                ["nodes"] = nodes,
                ["meshes"] = meshes,
                ["accessors"] = accessors,
                ["bufferViews"] = bufferViews,
                ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = _binary.Length }),
            };

            if (_materials.Count > 0)
            {
                gltf["materials"] = materials;
            }

            if (_images.Count > 0)
            {
                JsonArray images = new();
                foreach (JsonObject image in _images)
                {
                    images.Add(image);
                }

                JsonArray textures = new();
                foreach (JsonObject texture in _textures)
                {
                    textures.Add(texture);
                }

                gltf["images"] = images;
                gltf["textures"] = textures;
                gltf["samplers"] = new JsonArray(new JsonObject
                {
                    ["magFilter"] = 9729,
                    ["minFilter"] = 9729,
                    ["wrapS"] = 10497,
                    ["wrapT"] = 10497,
                });
            }

            if (_skins.Count > 0)
            {
                JsonArray skins = new();
                foreach (JsonObject skin in _skins)
                {
                    skins.Add(skin);
                }

                gltf["skins"] = skins;
            }

            byte[] json = JsonSerializer.SerializeToUtf8Bytes(gltf);
            int jsonPadding = (4 - json.Length % 4) % 4;
            int binaryPadding = (4 - (int)_binary.Length % 4) % 4;
            int total = checked(12 + 8 + json.Length + jsonPadding + 8
                + (int)_binary.Length + binaryPadding);
            return new BuiltGlb(json, jsonPadding, _binary, binaryPadding, total);
        }

        private void AddSkinAttributes(
            string partName,
            SkinWeightBuffer weights,
            JsonObject attributes)
        {
            if (weights.VertexCount <= 0 || weights.Indices.Length == 0)
            {
                throw new InvalidDataException($"{partName}: empty skin weight buffer.");
            }

            int vertexCount = weights.VertexCount;
            int influences = weights.Stride == 12 ? 1 : weights.Stride / 4;
            if (influences is not (1 or 4 or 8))
            {
                throw new InvalidDataException($"{partName}: weight stride {weights.Stride} is not exportable.");
            }

            if (_skeleton is null)
            {
                throw new InvalidDataException($"{partName}: skeleton is required for weights.");
            }

            if (weights.Indices.Length < vertexCount * influences)
            {
                throw new InvalidDataException($"{partName}: weight index buffer is short.");
            }

            if (influences > 1 && weights.Weights.Length < vertexCount * influences)
            {
                throw new InvalidDataException($"{partName}: weight value buffer is short.");
            }

            ushort[] joints0 = new ushort[vertexCount * 4];
            float[] weights0 = new float[vertexCount * 4];
            ushort[]? joints1 = null;
            float[]? weights1 = null;
            bool twoSets = influences > 4;
            if (twoSets)
            {
                joints1 = new ushort[vertexCount * 4];
                weights1 = new float[vertexCount * 4];
            }

            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                Dictionary<int, double> combined = new();
                int first = vertex * influences;
                for (int influence = 0; influence < influences; influence++)
                {
                    double weight = influences == 1
                        ? 1d
                        : weights.Weights[first + influence];
                    if (weight <= 0d)
                    {
                        continue;
                    }

                    int slot = weights.Indices[first + influence];
                    if ((uint)slot >= (uint)_skeleton.SlotToBone.Count)
                    {
                        throw new InvalidDataException(
                            $"{partName}: vertex {vertex} uses palette slot {slot} outside the skeleton palette.");
                    }

                    int bone = _skeleton.SlotToBone[slot];
                    if (bone < 0 || bone >= _skeleton.Bones.Count)
                    {
                        throw new InvalidDataException(
                            $"{partName}: vertex {vertex} palette slot {slot} is not bound to a skeleton bone.");
                    }

                    combined[bone] = combined.GetValueOrDefault(bone) + weight;
                }

                if (combined.Count == 0)
                {
                    throw new InvalidDataException(
                        $"{partName}: vertex {vertex} has no positive skin weight.");
                }

                if (combined.Count > 8)
                {
                    throw new InvalidDataException(
                        $"{partName}: vertex {vertex} has {combined.Count} influences; at most 8 are exportable.");
                }

                double total = combined.Values.Sum();
                List<KeyValuePair<int, double>> ordered = combined
                    .OrderByDescending(pair => pair.Value)
                    .ThenBy(pair => pair.Key)
                    .ToList();
                for (int index = 0; index < ordered.Count; index++)
                {
                    int target = index < 4 ? 0 : 1;
                    int lane = index & 3;
                    float value = (float)(ordered[index].Value / total);
                    if (target == 0)
                    {
                        joints0[vertex * 4 + lane] = (ushort)ordered[index].Key;
                        weights0[vertex * 4 + lane] = value;
                    }
                    else
                    {
                        joints1![vertex * 4 + lane] = (ushort)ordered[index].Key;
                        weights1![vertex * 4 + lane] = value;
                    }
                }
            }

            attributes["JOINTS_0"] = AddAccessor(
                AddBufferView(UShortBytes(joints0), ArrayBuffer),
                UnsignedShort,
                "VEC4",
                vertexCount);
            attributes["WEIGHTS_0"] = AddAccessor(
                AddBufferView(FloatBytes(weights0), ArrayBuffer),
                Float,
                "VEC4",
                vertexCount);
            if (twoSets)
            {
                attributes["JOINTS_1"] = AddAccessor(
                    AddBufferView(UShortBytes(joints1!), ArrayBuffer),
                    UnsignedShort,
                    "VEC4",
                    vertexCount);
                attributes["WEIGHTS_1"] = AddAccessor(
                    AddBufferView(FloatBytes(weights1!), ArrayBuffer),
                    Float,
                    "VEC4",
                    vertexCount);
            }
        }

        private Matrix4x4 BindLocal(int index)
        {
            SkeletonBone bone = _skeleton!.Bones[index];
            return bone.ParentIndex < 0
                ? bone.BindWorld
                : bone.BindWorld * _skeleton.BindInverses[bone.ParentIndex];
        }

        private int AddNode(JsonObject node)
        {
            int index = _nodes.Count;
            _nodes.Add(node);
            return index;
        }

        private int AddBufferView(ReadOnlySpan<byte> bytes, int? target)
        {
            int align = (4 - (int)_binary.Position % 4) % 4;
            for (int padding = 0; padding < align; padding++)
            {
                _binary.WriteByte(0);
            }

            int offset = (int)_binary.Position;
            _binary.Write(bytes);
            int index = _bufferViews.Count;
            JsonObject view = new()
            {
                ["buffer"] = 0,
                ["byteOffset"] = offset,
                ["byteLength"] = bytes.Length,
            };
            if (target is { } value)
            {
                view["target"] = value;
            }

            _bufferViews.Add(view);
            return index;
        }

        private int AddAccessor(
            int bufferView,
            uint componentType,
            string type,
            int count,
            bool normalized = false,
            float[]? min = null,
            float[]? max = null)
        {
            JsonObject accessor = new()
            {
                ["bufferView"] = bufferView,
                ["componentType"] = componentType,
                ["count"] = count,
                ["type"] = type,
            };
            if (normalized)
            {
                accessor["normalized"] = true;
            }

            if (min is not null)
            {
                accessor["min"] = new JsonArray(min.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
            }

            if (max is not null)
            {
                accessor["max"] = new JsonArray(max.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
            }

            int index = _accessors.Count;
            _accessors.Add(accessor);
            return index;
        }

        private int AddMaterial(GlbMaterial material)
        {
            string content = MaterialKey(material);
            if (_materialByContent.TryGetValue(content, out int known))
            {
                return known;
            }

            JsonObject pbr = new()
            {
                ["metallicFactor"] = material.MetallicFactor,
                ["roughnessFactor"] = material.RoughnessFactor,
            };
            Vector4 factor = material.BaseColorFactor ?? Vector4.One;
            pbr["baseColorFactor"] = new JsonArray(
                JsonValue.Create(factor.X),
                JsonValue.Create(factor.Y),
                JsonValue.Create(factor.Z),
                JsonValue.Create(factor.W));
            if (material.BaseColorPng is { Length: > 0 } png)
            {
                pbr["baseColorTexture"] = new JsonObject
                {
                    ["index"] = AddTexture(png),
                };
            }

            if (material.MetallicRoughnessPng is { Length: > 0 } orm)
            {
                pbr["metallicRoughnessTexture"] = new JsonObject
                {
                    ["index"] = AddTexture(orm),
                };
            }

            JsonObject value = new()
            {
                ["name"] = material.Name,
                ["pbrMetallicRoughness"] = pbr,
                ["doubleSided"] = material.DoubleSided,
            };
            if (material.NormalPng is { Length: > 0 } normal)
            {
                value["normalTexture"] = new JsonObject
                {
                    ["index"] = AddTexture(normal),
                    ["scale"] = material.NormalScale,
                };
            }

            if (material.OcclusionPng is { Length: > 0 } occlusion)
            {
                value["occlusionTexture"] = new JsonObject
                {
                    ["index"] = AddTexture(occlusion),
                    ["strength"] = material.OcclusionStrength,
                };
            }

            if (material.EmissivePng is { Length: > 0 } emissive)
            {
                value["emissiveTexture"] = new JsonObject
                {
                    ["index"] = AddTexture(emissive),
                };
                Vector3 emissiveFactor = material.EmissiveFactor ?? Vector3.One;
                value["emissiveFactor"] = new JsonArray(
                    JsonValue.Create(emissiveFactor.X),
                    JsonValue.Create(emissiveFactor.Y),
                    JsonValue.Create(emissiveFactor.Z));
            }

            string? alphaMode = material.AlphaMode
                ?? (material.Transparent ? "BLEND" : null);
            if (alphaMode is not null)
            {
                value["alphaMode"] = alphaMode;
            }

            if (material.AlphaCutoff is { } cutoff)
            {
                value["alphaCutoff"] = cutoff;
            }

            int index = _materials.Count;
            _materials.Add(value);
            _materialByContent.Add(content, index);
            return index;
        }

        private int AddTexture(byte[] png)
        {
            string hash = Convert.ToHexString(SHA256.HashData(png));
            if (_textureByHash.TryGetValue(hash, out int known))
            {
                return known;
            }

            int image = _images.Count;
            _images.Add(new JsonObject
            {
                ["name"] = $"texture_{image:000}",
                ["bufferView"] = AddBufferView(png, target: null),
                ["mimeType"] = "image/png",
            });
            int texture = _textures.Count;
            _textures.Add(new JsonObject { ["source"] = image, ["sampler"] = 0 });
            _textureByHash.Add(hash, texture);
            return texture;
        }

        private static GlbMaterial DefaultMaterial() =>
            new("unresolved", IsResolved: false);
    }

    private sealed class BuiltGlb(
        byte[] json, int jsonPadding, MemoryStream binary, int binaryPadding, int total)
    {
        internal int TotalBytes => total;

        internal void WriteTo(Stream output, CancellationToken cancellationToken)
        {
            Span<byte> header = stackalloc byte[20];
            BinaryPrimitives.WriteUInt32LittleEndian(header, GlbMagic);
            BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 2);
            BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)total);
            BinaryPrimitives.WriteUInt32LittleEndian(
                header[12..], (uint)(json.Length + jsonPadding));
            BinaryPrimitives.WriteUInt32LittleEndian(header[16..], JsonChunk);
            output.Write(header);
            output.Write(json);
            Span<byte> padding = stackalloc byte[4];
            padding.Fill(0x20);
            if (jsonPadding > 0)
            {
                output.Write(padding[..jsonPadding]);
            }

            byte[] buffer = binary.GetBuffer();
            Span<byte> binHeader = stackalloc byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(
                binHeader, (uint)(binary.Length + binaryPadding));
            BinaryPrimitives.WriteUInt32LittleEndian(binHeader[4..], BinChunk);
            output.Write(binHeader);
            const int chunkSize = 1024 * 1024;
            for (int offset = 0; offset < binary.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int size = Math.Min(chunkSize, (int)binary.Length - offset);
                output.Write(buffer, offset, size);
                offset += size;
            }

            if (binaryPadding > 0)
            {
                padding.Clear();
                output.Write(padding[..binaryPadding]);
            }
        }
    }

    // Names are descriptive labels; compare every exported input and texture byte.
    internal static bool MaterialContentEquals(GlbMaterial left, GlbMaterial right) =>
        string.Equals(MaterialKey(left), MaterialKey(right), StringComparison.Ordinal);

    private static string MaterialKey(GlbMaterial material)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AddFlag(hash, material.Transparent);
        AddFlag(hash, material.DoubleSided);
        AddFlag(hash, material.IsResolved);
        AddFlag(hash, material.Omit);
        AddFloat(hash, material.MetallicFactor);
        AddFloat(hash, material.RoughnessFactor);
        AddFloat(hash, material.NormalScale);
        AddFloat(hash, material.OcclusionStrength);
        AddNullableFloat(hash, material.AlphaCutoff);
        AddString(hash, material.AlphaMode);
        AddNullableVector4(hash, material.BaseColorFactor);
        AddNullableVector3(hash, material.EmissiveFactor);
        AddBytes(hash, material.BaseColorPng);
        AddBytes(hash, material.NormalPng);
        AddBytes(hash, material.MetallicRoughnessPng);
        AddBytes(hash, material.OcclusionPng);
        AddBytes(hash, material.EmissivePng);
        return Convert.ToHexString(hash.GetHashAndReset());

        static void AddFlag(IncrementalHash hash, bool value) =>
            hash.AppendData([value ? (byte)1 : (byte)0]);

        static void AddFloat(IncrementalHash hash, float value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, BitConverter.SingleToInt32Bits(value));
            hash.AppendData(bytes);
        }

        static void AddNullableFloat(IncrementalHash hash, float? value)
        {
            hash.AppendData([value.HasValue ? (byte)1 : (byte)0]);
            if (value is { } present)
            {
                AddFloat(hash, present);
            }
        }

        static void AddNullableVector4(IncrementalHash hash, Vector4? value)
        {
            hash.AppendData([value.HasValue ? (byte)1 : (byte)0]);
            if (value is { } present)
            {
                AddFloat(hash, present.X);
                AddFloat(hash, present.Y);
                AddFloat(hash, present.Z);
                AddFloat(hash, present.W);
            }
        }

        static void AddNullableVector3(IncrementalHash hash, Vector3? value)
        {
            hash.AppendData([value.HasValue ? (byte)1 : (byte)0]);
            if (value is { } present)
            {
                AddFloat(hash, present.X);
                AddFloat(hash, present.Y);
                AddFloat(hash, present.Z);
            }
        }

        static void AddString(IncrementalHash hash, string? value)
        {
            hash.AppendData([value is null ? (byte)0 : (byte)1]);
            if (value is null)
            {
                return;
            }

            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(value);
            AddLength(hash, bytes.Length);
            hash.AppendData(bytes);
        }

        static void AddBytes(IncrementalHash hash, byte[]? value)
        {
            hash.AppendData([value is null ? (byte)0 : (byte)1]);
            if (value is null)
            {
                return;
            }

            AddLength(hash, value.Length);
            hash.AppendData(value);
        }

        static void AddLength(IncrementalHash hash, int length)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, length);
            hash.AppendData(bytes);
        }
    }

    private static Vector3[]? NormalizeNormals(IReadOnlyList<Vector3> values)
    {
        Vector3[] result = new Vector3[values.Count];
        for (int index = 0; index < values.Count; index++)
        {
            Vector3 value = values[index];
            float lengthSquared = value.LengthSquared();
            if (!float.IsFinite(lengthSquared) || lengthSquared < 1e-12f)
            {
                return null;
            }

            result[index] = value / MathF.Sqrt(lengthSquared);
        }

        return result;
    }

    private static byte[] Vector3Bytes(IReadOnlyList<Vector3> values)
    {
        byte[] bytes = new byte[values.Count * 12];
        for (int index = 0; index < values.Count; index++)
        {
            Vector3 value = values[index];
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 12), value.X);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 12 + 4), value.Y);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 12 + 8), value.Z);
        }

        return bytes;
    }

    private static byte[] Vector2Bytes(IReadOnlyList<Vector2> values)
    {
        byte[] bytes = new byte[values.Count * 8];
        for (int index = 0; index < values.Count; index++)
        {
            Vector2 value = values[index];
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 8), value.X);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 8 + 4), value.Y);
        }

        return bytes;
    }

    private static byte[] Vector4Bytes(IReadOnlyList<Vector4> values)
    {
        byte[] bytes = new byte[values.Count * 16];
        for (int index = 0; index < values.Count; index++)
        {
            Vector4 value = values[index];
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 16), value.X);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 16 + 4), value.Y);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 16 + 8), value.Z);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 16 + 12), value.W);
        }

        return bytes;
    }

    // A custom attribute keeps Blender from treating the stored bytes as albedo.
    private static byte[] RawColorBytes(IReadOnlyList<Vector4> values)
    {
        byte[] bytes = new byte[values.Count * 4];
        for (int index = 0; index < values.Count; index++)
        {
            Vector4 value = values[index];
            bytes[index * 4] = Byte(value.X);
            bytes[index * 4 + 1] = Byte(value.Y);
            bytes[index * 4 + 2] = Byte(value.Z);
            bytes[index * 4 + 3] = Byte(value.W);
        }

        return bytes;
    }

    private static byte Byte(float value) =>
        (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);

    // The packed fourth byte has no established handedness convention.
    // glTF expects the signed bitangent handedness in w.
    private static Vector4[]? BuildTangents(MeshSurface surface)
    {
        Vector3[] positions = surface.Geometry.Positions.ToArray();
        Vector3[] normals = surface.Geometry.Normals.ToArray();
        Vector2[] uvs = surface.Uvs.ToArray();
        int[] indices = surface.Geometry.Indices.ToArray();
        if (positions.Length == 0
            || normals.Length != positions.Length
            || uvs.Length != positions.Length
            || indices.Length < 3)
        {
            return null;
        }

        for (int index = 0; index < normals.Length; index++)
        {
            if (!float.IsFinite(normals[index].LengthSquared())
                || normals[index].LengthSquared() < 1e-12f)
            {
                return null;
            }

            normals[index] = Vector3.Normalize(normals[index]);
        }

        Vector3[] tangents = new Vector3[positions.Length];
        Vector3[] bitangents = new Vector3[positions.Length];
        for (int triangle = 0; triangle + 2 < indices.Length; triangle += 3)
        {
            int i0 = indices[triangle];
            int i1 = indices[triangle + 1];
            int i2 = indices[triangle + 2];
            Vector3 edge1 = positions[i1] - positions[i0];
            Vector3 edge2 = positions[i2] - positions[i0];
            Vector2 delta1 = uvs[i1] - uvs[i0];
            Vector2 delta2 = uvs[i2] - uvs[i0];
            float determinant = (delta1.X * delta2.Y) - (delta2.X * delta1.Y);
            if (!float.IsFinite(determinant) || MathF.Abs(determinant) < 1e-12f)
            {
                continue;
            }

            float scale = 1f / determinant;
            Vector3 tangent = ((edge1 * delta2.Y) - (edge2 * delta1.Y)) * scale;
            Vector3 bitangent = ((edge2 * delta1.X) - (edge1 * delta2.X)) * scale;
            tangents[i0] += tangent;
            tangents[i1] += tangent;
            tangents[i2] += tangent;
            bitangents[i0] += bitangent;
            bitangents[i1] += bitangent;
            bitangents[i2] += bitangent;
        }

        Vector4[] result = new Vector4[positions.Length];
        for (int index = 0; index < positions.Length; index++)
        {
            Vector3 normal = normals[index];
            Vector3 tangent = tangents[index];
            tangent -= normal * Vector3.Dot(normal, tangent);
            if (!float.IsFinite(tangent.LengthSquared()) || tangent.LengthSquared() < 1e-12f)
            {
                Vector3 axis = MathF.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
                tangent = Vector3.Normalize(Vector3.Cross(axis, normal));
            }
            else
            {
                tangent = Vector3.Normalize(tangent);
            }

            float handedness = Vector3.Dot(Vector3.Cross(normal, tangent), bitangents[index]) < 0f
                ? -1f
                : 1f;
            result[index] = new Vector4(tangent, handedness);
        }

        return result;
    }

    private static byte[] FloatBytes(IReadOnlyList<float> values)
    {
        byte[] bytes = new byte[values.Count * 4];
        for (int index = 0; index < values.Count; index++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * 4), values[index]);
        }

        return bytes;
    }

    private static byte[] UShortBytes(IReadOnlyList<ushort> values)
    {
        byte[] bytes = new byte[values.Count * 2];
        for (int index = 0; index < values.Count; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 2), values[index]);
        }

        return bytes;
    }

    private static byte[] IndexBytes(IReadOnlyList<int> values)
    {
        byte[] bytes = new byte[values.Count * 4];
        for (int index = 0; index < values.Count; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * 4), (uint)values[index]);
        }

        return bytes;
    }

    private static byte[] MatrixBytes(IReadOnlyList<Matrix4x4> values)
    {
        byte[] bytes = new byte[values.Count * 64];
        for (int index = 0; index < values.Count; index++)
        {
            WriteMatrix(bytes.AsSpan(index * 64), values[index]);
        }

        return bytes;
    }

    private static void WriteMatrix(Span<byte> destination, Matrix4x4 matrix)
    {
        float[] values = AffineValues(matrix);
        for (int index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(destination[(index * 4)..], values[index]);
        }
    }

    private static JsonArray MatrixArray(Matrix4x4 matrix)
    {
        float[] values = AffineValues(matrix);
        return new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    }

    private static bool IsDefaultMatrix(Matrix4x4 matrix)
    {
        const float tolerance = 1e-6f;
        return MathF.Abs(matrix.M11 - 1f) <= tolerance
            && MathF.Abs(matrix.M12) <= tolerance
            && MathF.Abs(matrix.M13) <= tolerance
            && MathF.Abs(matrix.M14) <= tolerance
            && MathF.Abs(matrix.M21) <= tolerance
            && MathF.Abs(matrix.M22 - 1f) <= tolerance
            && MathF.Abs(matrix.M23) <= tolerance
            && MathF.Abs(matrix.M24) <= tolerance
            && MathF.Abs(matrix.M31) <= tolerance
            && MathF.Abs(matrix.M32) <= tolerance
            && MathF.Abs(matrix.M33 - 1f) <= tolerance
            && MathF.Abs(matrix.M34) <= tolerance
            && MathF.Abs(matrix.M41) <= tolerance
            && MathF.Abs(matrix.M42) <= tolerance
            && MathF.Abs(matrix.M43) <= tolerance
            && MathF.Abs(matrix.M44 - 1f) <= tolerance;
    }

    // Float composition can drift from 1; glTF requires an exactly affine last column.
    private static float[] AffineValues(Matrix4x4 matrix) =>
    [
        matrix.M11, matrix.M12, matrix.M13, 0f,
        matrix.M21, matrix.M22, matrix.M23, 0f,
        matrix.M31, matrix.M32, matrix.M33, 0f,
        matrix.M41, matrix.M42, matrix.M43, 1f,
    ];

    private static float[] Vector3Min(IReadOnlyList<Vector3> values)
    {
        Vector3 min = values[0];
        for (int index = 1; index < values.Count; index++)
        {
            min = Vector3.Min(min, values[index]);
        }

        return [min.X, min.Y, min.Z];
    }

    private static float[] Vector3Max(IReadOnlyList<Vector3> values)
    {
        Vector3 max = values[0];
        for (int index = 1; index < values.Count; index++)
        {
            max = Vector3.Max(max, values[index]);
        }

        return [max.X, max.Y, max.Z];
    }
}
