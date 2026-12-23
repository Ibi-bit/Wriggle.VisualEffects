# Wriggle.VisualEffects

Optional reusable Raylib-cs effect: explosion circles.

## Use

Add this repository as a Git submodule and include `VisualEffects/**/*.cs` in the consuming project, or reference `Wriggle.VisualEffects.csproj` directly.

## Bloom

Only what you draw inside `bloom.Draw` glows.

```csharp
var bloom = new Bloom();            // after InitWindow

// between BeginDrawing and EndDrawing
DrawWorld();
DrawExplosions();                   // the things themselves
bloom.Draw(() => DrawExplosions()); // their glow, added on top

// change any of these whenever you like
bloom.Settings.Intensity = 3f;
bloom.Settings.Threshold = 0.2f;
bloom.Settings.Levels = 6;
bloom.Settings.Tint = new Vector3(1f, 0.8f, 0.6f);

bloom.Dispose();                    // before CloseWindow
```

## Fire

```csharp
var fire = new FireEffect();
fire.Ignite(position, seconds: 4f);
fire.Settings.Size = 2f;

fire.Update(dt);
fire.Draw(origin, scale);           // draw it in bloom.Draw too to make it glow
```

## Lighting

Line-of-sight lighting for a tile grid: the viewer can't see round corners, and point lights cast shadows.

```csharp
var lighting = new Lighting(width, height);   // in tiles, after InitWindow
lighting.SetOpaque(x, y, true);               // whenever a wall appears or breaks

// between BeginDrawing and EndDrawing
lighting.Render(playerTile, lights);
DrawWorld();
bloom.Draw(() => { DrawGlowing(); lighting.Apply(origin, tileSize); }); // or hidden things glow round corners
lighting.Apply(origin, tileSize);                                       // darkens what the player can't see
DrawUI();

// lights is any IEnumerable<PointLight>, up to 24
new PointLight(at, Radius: 28f, Color: new Vector3(1f, 0.5f, 0.16f));

lighting.Settings.Unseen = 0.1f;              // change any setting whenever you like
lighting.Dispose();                           // before CloseWindow
```
