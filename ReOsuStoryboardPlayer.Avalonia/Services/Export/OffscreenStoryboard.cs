using System;
using System.Collections.Generic;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using ReOsuStoryboardPlayer.Core.Base;
using ReOsuStoryboardPlayer.Core.Kernel;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Export;

public sealed class OffscreenStoryboard : IDisposable
{
    private readonly StoryboardUpdater updater;
    private readonly StoryboardFrame frame;
    private readonly StoryboardResource resources;
    private readonly StoryboardFilterQuality quality;
    private readonly bool antialias;
    private readonly bool wide;
    private StoryboardSpriteRenderer renderer;

    internal OffscreenStoryboard(List<StoryboardObject> objects, StoryboardResource resources,
        StoryboardFilterQuality quality, bool antialias, bool wide)
    {
        updater = StoryboardUpdater.CreateForPlayback(objects);
        frame = new StoryboardFrame(updater.UpdatingStoryboardObjects.Capacity);
        this.resources = resources;
        this.quality = quality;
        this.antialias = antialias;
        this.wide = wide;
    }

    public void Draw(SKSurface surface, int width, int height, double timeMs)
    {
        renderer ??= new StoryboardSpriteRenderer(backend: surface.Context?.Backend);
        updater.Update((float)timeMs, frame);
        surface.Canvas.Clear(SKColors.Black);
        renderer.DrawFrame(surface.Canvas, frame.Sprites, resources, quality, antialias, wide, width, height);
    }

    public void Dispose()
    {
        renderer?.Dispose();
        resources.Dispose();
    }
}
