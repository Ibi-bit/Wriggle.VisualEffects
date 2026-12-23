using System.Numerics;
using Raylib_cs;

namespace Wriggle.VisualEffects;

/// <summary>Everything here is read every frame, so it can be changed while the game is running.</summary>
public sealed class LightingSettings
{
    public bool Enabled = true;
    /// <summary>How bright things are right next to the viewer, 0-1.</summary>
    public float Brightness = 0.85f;
    /// <summary>How far the viewer's light reaches before it has faded to <see cref="FarBrightness"/>, in tiles.</summary>
    public float Range = 75f;
    public float FarBrightness = 0.3f;
    /// <summary>How much shows of what the viewer can't see. 0 is pitch black.</summary>
    public float Unseen = 0f;
}

/// <param name="At">Position in tiles.</param>
/// <param name="Radius">Reach in tiles.</param>
/// <param name="Color">Colour times intensity; can go above 1.</param>
public readonly record struct PointLight(Vector2 At, float Radius, Vector3 Color);

/// <summary>
/// Line-of-sight lighting for a tile grid. The viewer only sees what they have a clear line to, and point lights
/// cast shadows off the same tiles. Tell it which tiles are opaque with <see cref="SetOpaque"/> whenever they change.
/// <para>Each frame: <see cref="Render"/> (outside any texture, shader or camera mode), draw your world, <see cref="Apply"/>, draw your UI.
/// If you use <see cref="Bloom"/>, also call Apply at the end of its callback, or hidden things glow round corners.</para>
/// </summary>
public sealed class Lighting : IDisposable
{
    public const int MaxLights = 24;
    private const int PixelsPerTile = 4;

    private const string Source = """
        #version 330
        in vec2 fragTexCoord;
        out vec4 finalColor;
        uniform sampler2D texture0;
        uniform vec2 size;
        uniform vec2 viewer;
        uniform vec4 look; // brightness, range, far brightness, unseen
        uniform int count;
        uniform vec4 lights[24];  // x, y, radius
        uniform vec4 colours[24];

        bool solid(ivec2 t) {
            if (t.x < 0 || t.y < 0 || t.x >= int(size.x) || t.y >= int(size.y)) return false;
            return texelFetch(texture0, t, 0).r > 0.5;
        }

        // Visits every tile the line crosses, so it can't slip between tiles that touch diagonally.
        bool clearLine(vec2 a, vec2 b) {
            vec2 d = b - a;
            ivec2 t = ivec2(floor(a));
            ivec2 s = ivec2(sign(d));
            vec2 delta = 1.0 / max(abs(d), vec2(1e-8));
            vec2 next = mix(a - floor(a), floor(a) + 1.0 - a, vec2(greaterThan(d, vec2(0)))) * delta;
            for (int i = 0; i < 512; i++) {
                if (min(next.x, next.y) >= 1.0) return true;
                if (abs(next.x - next.y) < 1e-6) {
                    if (solid(t + ivec2(s.x, 0)) || solid(t + ivec2(0, s.y))) return false;
                    t += s; next += delta;
                }
                else if (next.x < next.y) { t.x += s.x; next.x += delta.x; }
                else { t.y += s.y; next.y += delta.y; }
                if (solid(t)) return false;
            }
            return true;
        }

        float reaches(vec2 from, vec2 p, int maxDepth) {
            ivec2 t = ivec2(floor(p));
            if (!solid(t)) return clearLine(from, p) ? 1.0 : 0.0;
            // A wall shows if the open space in front of it does. Lights only get one tile in, or they'd shine through.
            for (int depth = 1; depth <= maxDepth; depth++)
                for (int y = -1; y <= 1; y++)
                    for (int x = -1; x <= 1; x++) {
                        ivec2 o = ivec2(x, y);
                        if (o == ivec2(0) || solid(t + o * depth)) continue;
                        if (depth == 2 && (!solid(t + o) || x * y != 0)) continue;
                        vec2 lo = vec2(t + o * depth) + 0.02;
                        if (clearLine(from, clamp(p, lo, lo + 0.96))) return 1.0;
                    }
            return 0.0;
        }

        void main() {
            vec2 p = fragTexCoord * size;
            vec3 c = vec3(look.w);
            if (reaches(viewer, p, 2) > 0.0) {
                vec3 lit = vec3(mix(look.x, look.z, smoothstep(0.0, look.y, distance(viewer, p))));
                // Not on the back row of a wall, which may be lit from the other side.
                int n = reaches(viewer, p, 1) > 0.0 ? count : 0;
                for (int i = 0; i < n; i++) {
                    float k = 1.0 - distance(lights[i].xy, p) / lights[i].z;
                    if (k > 0.0) lit += colours[i].rgb * k * k * reaches(lights[i].xy, p, 1);
                }
                c = max(c, lit);
            }
            finalColor = vec4(min(c, vec3(1.0)), 1.0);
        }
        """;

    public LightingSettings Settings { get; } = new();

    private readonly int _width, _height;
    private readonly Color[] _tiles;
    private bool _dirty = true;
    private readonly Shader _shader;
    private readonly Texture2D _occluders;
    private readonly RenderTexture2D _map;
    private readonly int _size, _viewer, _look, _count, _lightsAt, _coloursAt;
    private readonly Vector4[] _lights = new Vector4[MaxLights], _colours = new Vector4[MaxLights];

    public Lighting(int width, int height)
    {
        (_width, _height) = (width, height);
        _tiles = new Color[width * height];
        Array.Fill(_tiles, Color.Black);
        _shader = Raylib.LoadShaderFromMemory(null, Source);
        if (!Raylib.IsShaderValid(_shader))
            throw new InvalidOperationException("Lighting shader failed to compile, see the raylib log.");
        _size = Raylib.GetShaderLocation(_shader, "size");
        _viewer = Raylib.GetShaderLocation(_shader, "viewer");
        _look = Raylib.GetShaderLocation(_shader, "look");
        _count = Raylib.GetShaderLocation(_shader, "count");
        _lightsAt = Raylib.GetShaderLocation(_shader, "lights");
        _coloursAt = Raylib.GetShaderLocation(_shader, "colours");
        Image image = Raylib.GenImageColor(width, height, Color.Black);
        _occluders = Raylib.LoadTextureFromImage(image);
        Raylib.UnloadImage(image);
        Raylib.SetTextureFilter(_occluders, TextureFilter.Point);
        _map = Raylib.LoadRenderTexture(width * PixelsPerTile, height * PixelsPerTile);
        Raylib.SetTextureFilter(_map.Texture, TextureFilter.Bilinear);
        Raylib.SetTextureWrap(_map.Texture, TextureWrap.Clamp);
    }

    public void SetOpaque(int x, int y, bool opaque)
    {
        if (x < 0 || y < 0 || x >= _width || y >= _height) return;
        _tiles[y * _width + x] = opaque ? Color.White : Color.Black;
        _dirty = true;
    }

    /// <summary>Whether there is a clear line between two points, in tiles. The tile <paramref name="to"/> is in doesn't count.</summary>
    public bool CanSee(Vector2 from, Vector2 to)
    {
        int x = (int)MathF.Floor(from.X), y = (int)MathF.Floor(from.Y);
        int endX = (int)MathF.Floor(to.X), endY = (int)MathF.Floor(to.Y);
        var d = to - from;
        int stepX = Math.Sign(d.X), stepY = Math.Sign(d.Y);
        float deltaX = 1f / MathF.Max(MathF.Abs(d.X), 1e-8f), deltaY = 1f / MathF.Max(MathF.Abs(d.Y), 1e-8f);
        float nextX = (d.X > 0 ? x + 1 - from.X : from.X - x) * deltaX;
        float nextY = (d.Y > 0 ? y + 1 - from.Y : from.Y - y) * deltaY;
        bool Solid(int tx, int ty) => tx >= 0 && ty >= 0 && tx < _width && ty < _height && _tiles[ty * _width + tx].R > 127;
        while (MathF.Min(nextX, nextY) < 1f)
        {
            if (MathF.Abs(nextX - nextY) < 1e-6f)
            {
                if (Solid(x + stepX, y) || Solid(x, y + stepY)) return false;
                x += stepX; y += stepY; nextX += deltaX; nextY += deltaY;
            }
            else if (nextX < nextY) { x += stepX; nextX += deltaX; }
            else { y += stepY; nextY += deltaY; }
            if (x == endX && y == endY) return true;
            if (Solid(x, y)) return false;
        }
        return true;
    }

    /// <param name="viewer">Where the player is looking from, in tiles.</param>
    /// <param name="lights">Extra lights. Only the first <see cref="MaxLights"/> are used.</param>
    public void Render(Vector2 viewer, IEnumerable<PointLight> lights)
    {
        if (!Settings.Enabled) return;
        if (_dirty) { Raylib.UpdateTexture(_occluders, _tiles); _dirty = false; }

        int count = 0;
        foreach (var light in lights)
        {
            if (count == MaxLights) break;
            if (light.Radius <= 0f) continue;
            _lights[count] = new Vector4(light.At, light.Radius, 0f);
            _colours[count++] = new Vector4(light.Color, 0f);
        }

        var s = Settings;
        Raylib.SetShaderValue(_shader, _size, new Vector2(_width, _height), ShaderUniformDataType.Vec2);
        Raylib.SetShaderValue(_shader, _viewer, viewer, ShaderUniformDataType.Vec2);
        Raylib.SetShaderValue(_shader, _look, new Vector4(s.Brightness, MathF.Max(1f, s.Range), s.FarBrightness, s.Unseen), ShaderUniformDataType.Vec4);
        Raylib.SetShaderValue(_shader, _count, count, ShaderUniformDataType.Int);
        if (count > 0)
        {
            Raylib.SetShaderValueV(_shader, _lightsAt, _lights, ShaderUniformDataType.Vec4, count);
            Raylib.SetShaderValueV(_shader, _coloursAt, _colours, ShaderUniformDataType.Vec4, count);
        }

        Raylib.BeginTextureMode(_map);
        Raylib.BeginShaderMode(_shader);
        Raylib.DrawTexturePro(_occluders, new Rectangle(0, 0, _width, _height),
            new Rectangle(0, 0, _map.Texture.Width, _map.Texture.Height), Vector2.Zero, 0f, Color.White);
        Raylib.EndShaderMode();
        Raylib.EndTextureMode();
    }

    /// <summary>Darkens whatever has been drawn so far by the last <see cref="Render"/>.</summary>
    /// <param name="origin">Screen position of tile (0, 0).</param>
    /// <param name="tileSize">Size of one tile on screen.</param>
    public void Apply(Vector2 origin, float tileSize)
    {
        if (!Settings.Enabled) return;
        Raylib.BeginBlendMode(BlendMode.Multiplied);
        // Render textures are stored upside down, hence the negative source height.
        Raylib.DrawTexturePro(_map.Texture, new Rectangle(0, 0, _map.Texture.Width, -_map.Texture.Height),
            new Rectangle(origin.X, origin.Y, _width * tileSize, _height * tileSize), Vector2.Zero, 0f, Color.White);
        Raylib.EndBlendMode();
    }

    public void Dispose()
    {
        Raylib.UnloadShader(_shader);
        Raylib.UnloadTexture(_occluders);
        Raylib.UnloadRenderTexture(_map);
    }
}
