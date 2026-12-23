using System.Numerics;
using Raylib_cs;

namespace Wriggle.VisualEffects;

/// <summary>Everything here is read every frame, so it can be changed while the game is running.</summary>
public sealed class BloomSettings
{
    public bool Enabled = true;
    /// <summary>How bright the glow is.</summary>
    public float Intensity = 2.2f;
    /// <summary>How bright a pixel has to be before it glows, 0-1.</summary>
    public float Threshold = 0.15f;
    /// <summary>How gradually pixels near the threshold fade into glowing, as a fraction of the threshold (0-1).</summary>
    public float Knee = 0.2f;
    /// <summary>How far each blur step spreads.</summary>
    public float Radius = 1f;
    /// <summary>Number of blur steps (1-8). Each one roughly doubles the reach of the glow.</summary>
    public int Levels = 5;
    public Vector3 Tint = Vector3.One;
}

/// <summary>
/// Selective bloom: only what you draw inside <see cref="Draw"/> glows.
/// Call it between BeginDrawing and EndDrawing, outside any other texture, shader or camera mode.
/// </summary>
public sealed class Bloom : IDisposable
{
    private const int MaxLevels = 8;

    private const string DownSource = """
        #version 330
        in vec2 fragTexCoord;
        out vec4 finalColor;
        uniform sampler2D texture0;
        uniform vec2 texel;
        uniform float threshold;
        uniform float knee;
        void main() {
            vec3 c = 0.25 * (texture(texture0, fragTexCoord + texel * vec2(-1, -1)).rgb
                           + texture(texture0, fragTexCoord + texel * vec2( 1, -1)).rgb
                           + texture(texture0, fragTexCoord + texel * vec2(-1,  1)).rgb
                           + texture(texture0, fragTexCoord + texel * vec2( 1,  1)).rgb);
            float b = max(c.r, max(c.g, c.b));
            float k = knee * threshold;
            float soft = clamp(b - threshold + k, 0.0, 2.0 * k);
            soft = soft * soft / (4.0 * k + 1e-5);
            c *= max(soft, b - threshold) / max(b, 1e-5);
            finalColor = vec4(c, 1.0);
        }
        """;

    private const string UpSource = """
        #version 330
        in vec2 fragTexCoord;
        out vec4 finalColor;
        uniform sampler2D texture0;
        uniform vec2 texel;
        uniform vec3 gain;
        uniform float weight;
        void main() {
            vec3 c = texture(texture0, fragTexCoord).rgb * 4.0;
            c += texture(texture0, fragTexCoord + texel * vec2(-1, 0)).rgb * 2.0;
            c += texture(texture0, fragTexCoord + texel * vec2( 1, 0)).rgb * 2.0;
            c += texture(texture0, fragTexCoord + texel * vec2( 0,-1)).rgb * 2.0;
            c += texture(texture0, fragTexCoord + texel * vec2( 0, 1)).rgb * 2.0;
            c += texture(texture0, fragTexCoord + texel * vec2(-1,-1)).rgb;
            c += texture(texture0, fragTexCoord + texel * vec2( 1,-1)).rgb;
            c += texture(texture0, fragTexCoord + texel * vec2(-1, 1)).rgb;
            c += texture(texture0, fragTexCoord + texel * vec2( 1, 1)).rgb;
            finalColor = vec4(c / 16.0 * gain, weight);
        }
        """;

    public BloomSettings Settings { get; } = new();

    private readonly Shader _down, _up;
    private readonly int _downTexel, _threshold, _knee, _upTexel, _gain, _weight;
    private readonly RenderTexture2D[] _levels = new RenderTexture2D[MaxLevels + 1];
    private int _width, _height;

    public Bloom()
    {
        _down = Load(DownSource);
        _up = Load(UpSource);
        _downTexel = Raylib.GetShaderLocation(_down, "texel");
        _threshold = Raylib.GetShaderLocation(_down, "threshold");
        _knee = Raylib.GetShaderLocation(_down, "knee");
        _upTexel = Raylib.GetShaderLocation(_up, "texel");
        _gain = Raylib.GetShaderLocation(_up, "gain");
        _weight = Raylib.GetShaderLocation(_up, "weight");
    }

    private static Shader Load(string fragment)
    {
        Shader shader = Raylib.LoadShaderFromMemory(null, fragment);
        if (!Raylib.IsShaderValid(shader))
            throw new InvalidOperationException("Bloom shader failed to compile, see the raylib log.");
        return shader;
    }

    /// <summary>
    /// Draws the glow for whatever <paramref name="drawGlowing"/> draws, on top of the screen.
    /// It only adds the glow: draw the objects themselves as normal too.
    /// If they are drawn through a camera, pass it here rather than calling BeginMode2D in the callback.
    /// </summary>
    public void Draw(Action drawGlowing, Camera2D? camera = null)
    {
        if (!Settings.Enabled || Settings.Intensity <= 0f) return;
        int width = Raylib.GetRenderWidth(), height = Raylib.GetRenderHeight();
        if (width < 2 || height < 2) return;
        if (width != _width || height != _height) Allocate(width, height);
        int count = Math.Clamp(Settings.Levels, 1, MaxLevels);

        // Level 0 is half resolution and holds the glowing things, unblurred.
        Raylib.BeginTextureMode(_levels[0]);
        Raylib.ClearBackground(Color.Black);
        Camera2D view = camera ?? new Camera2D(Vector2.Zero, Vector2.Zero, 0f, 1f);
        float scale = (float)_levels[0].Texture.Width / Raylib.GetScreenWidth();
        view.Offset *= scale;
        view.Zoom *= scale;
        Raylib.BeginMode2D(view);
        drawGlowing();
        Raylib.EndMode2D();
        Raylib.EndTextureMode();

        for (int i = 1; i <= count; i++)
        {
            Texture2D source = _levels[i - 1].Texture;
            Set(_down, _downTexel, new Vector2(1f / source.Width, 1f / source.Height));
            Set(_down, _threshold, i == 1 ? Settings.Threshold : 0f);
            Set(_down, _knee, i == 1 ? Settings.Knee : 0f);
            Raylib.BeginTextureMode(_levels[i]);
            Raylib.ClearBackground(Color.Black);
            Raylib.BeginShaderMode(_down);
            Blit(source, _levels[i].Texture.Width, _levels[i].Texture.Height);
            Raylib.EndShaderMode();
            Raylib.EndTextureMode();
        }

        for (int i = count; i > 1; i--)
        {
            Texture2D source = _levels[i].Texture;
            Set(_up, _upTexel, new Vector2(Settings.Radius / source.Width, Settings.Radius / source.Height));
            Set(_up, _gain, Vector3.One);
            // A running average of the levels. Summing them would clip in an 8-bit texture.
            int merged = count - i + 1;
            Set(_up, _weight, merged / (merged + 1f));
            Raylib.BeginTextureMode(_levels[i - 1]);
            Raylib.BeginBlendMode(BlendMode.Alpha);
            Raylib.BeginShaderMode(_up);
            Blit(source, _levels[i - 1].Texture.Width, _levels[i - 1].Texture.Height);
            Raylib.EndShaderMode();
            Raylib.EndBlendMode();
            Raylib.EndTextureMode();
        }

        Texture2D glow = _levels[1].Texture;
        Set(_up, _upTexel, new Vector2(Settings.Radius / glow.Width, Settings.Radius / glow.Height));
        Set(_up, _gain, Settings.Tint * Settings.Intensity);
        Set(_up, _weight, 1f);
        Raylib.BeginBlendMode(BlendMode.Additive);
        Raylib.BeginShaderMode(_up);
        Blit(glow, Raylib.GetScreenWidth(), Raylib.GetScreenHeight());
        Raylib.EndShaderMode();
        Raylib.EndBlendMode();
    }

    // Render textures are stored upside down, hence the negative source height.
    private static void Blit(Texture2D source, int width, int height) =>
        Raylib.DrawTexturePro(source, new Rectangle(0, 0, source.Width, -source.Height),
            new Rectangle(0, 0, width, height), Vector2.Zero, 0f, Color.White);

    private static void Set(Shader shader, int location, float value) =>
        Raylib.SetShaderValue(shader, location, value, ShaderUniformDataType.Float);
    private static void Set(Shader shader, int location, Vector2 value) =>
        Raylib.SetShaderValue(shader, location, value, ShaderUniformDataType.Vec2);
    private static void Set(Shader shader, int location, Vector3 value) =>
        Raylib.SetShaderValue(shader, location, value, ShaderUniformDataType.Vec3);

    private void Allocate(int width, int height)
    {
        Free();
        (_width, _height) = (width, height);
        for (int i = 0; i < _levels.Length; i++)
        {
            _levels[i] = Raylib.LoadRenderTexture(Math.Max(1, width >> (i + 1)), Math.Max(1, height >> (i + 1)));
            Raylib.SetTextureFilter(_levels[i].Texture, TextureFilter.Bilinear);
            Raylib.SetTextureWrap(_levels[i].Texture, TextureWrap.Clamp);
        }
    }

    private void Free()
    {
        if (_width == 0) return;
        foreach (var level in _levels) Raylib.UnloadRenderTexture(level);
        _width = _height = 0;
    }

    public void Dispose()
    {
        Free();
        Raylib.UnloadShader(_down);
        Raylib.UnloadShader(_up);
    }
}
