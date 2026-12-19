using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Android.Views;
using AndroidX.Core.Content;
using Avalonia;
using Avalonia.Android;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Android.Utils.Logging;
using ReOsuStoryboardPlayer.Avalonia.Utils.Injections;

namespace ReOsuStoryboardPlayer.Avalonia.Android;

[Application]
public class AndroidApp : AvaloniaAndroidApplication<App>
{
    protected AndroidApp(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        return base.CustomizeAppBuilder(builder)
            .AppendDependencyInject(collection =>
            {
                collection.AddReOsuStoryboardPlayerAvaloniaAndroid();

                collection.AddLogging(o =>
                {
                    o.SetMinimumLevel(LogLevel.Debug);
                    o.AddProvider(new LogcatLoggerProvider());
                    o.AddDebug();
                });
            })
            .LogToTrace()
            .WithInterFont();
    }
}

[Activity(
    Label = "ReOsuStoryboardPlayer.Avalonia.Android",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    MainLauncher = true,
    ScreenOrientation = ScreenOrientation.Landscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
    public override void StartActivityForResult(Intent intent, int requestCode)
    {
        // Avalonia 12.2 supplies video/mp4 as a filter but leaves the document type as */*.
        // DocumentsUI then treats the extension as part of the name and creates "song.mp4 (1)".
        if (intent?.Action == Intent.ActionChooser &&
            IntentCompat.GetParcelableExtra(intent, Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent))) is Intent document &&
            document.Action == Intent.ActionCreateDocument && document.Type == "*/*" &&
            document.GetStringArrayExtra(Intent.ExtraMimeTypes) is ["video/mp4"])
        {
            document.SetType("video/mp4");
            intent.PutExtra(Intent.ExtraIntent, document);
        }
        base.StartActivityForResult(intent, requestCode);
    }

    protected override void OnCreate(Bundle savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
    }

    protected override void OnResume()
    {
        base.OnResume();
        EnterFullScreen();
    }

    private void EnterFullScreen()
    {
        // 隐藏状态栏和导航栏
        Window.AddFlags(WindowManagerFlags.Fullscreen);
        Window.DecorView.SystemUiVisibility =
            (StatusBarVisibility)(
                SystemUiFlags.LayoutStable |
                SystemUiFlags.LayoutHideNavigation |
                SystemUiFlags.LayoutFullscreen |
                SystemUiFlags.HideNavigation |
                SystemUiFlags.Fullscreen |
                SystemUiFlags.ImmersiveSticky
            );
    }
}
