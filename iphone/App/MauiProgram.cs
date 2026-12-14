using Microsoft.Maui.LifecycleEvents;

namespace BandcampBenrify.Phone;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp() => MauiApp.CreateBuilder()
        .UseMauiApp<App>()
        .ConfigureLifecycleEvents(events =>
        {
#if IOS
            // 組にするリンクは、アプリが閉じていたときは起動と一緒に、開いていたときは別に届く
            events.AddiOS(ios => ios
                .SceneWillConnect((_, _, options) => OpenLinks(options.UrlContexts))
                .SceneOpenUrl((_, contexts) => OpenLinks(contexts)));
#endif
        })
        .Build();

#if IOS
    private static bool OpenLinks(Foundation.NSSet<UIKit.UIOpenUrlContext>? contexts)
    {
        foreach (var context in contexts?.ToArray() ?? [])
        {
            IncomingLinks.Receive(context.Url.AbsoluteString ?? "");
        }

        return true;
    }
#endif
}
