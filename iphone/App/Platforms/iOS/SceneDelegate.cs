using Foundation;

namespace BandcampBenrify.Phone;

/// <summary>iOS 27 の起動方式。これと Info.plist の UIApplicationSceneManifest がないと起動時に落ちる。</summary>
[Register("SceneDelegate")]
public class SceneDelegate : MauiUISceneDelegate
{
}
