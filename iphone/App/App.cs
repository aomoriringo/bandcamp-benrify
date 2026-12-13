namespace BandcampBenrify.Phone;

public sealed class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        UserAppTheme = AppTheme.Dark;
        var window = new Window(new NavigationPage(new MainPage())
        {
            BarBackgroundColor = Color.FromArgb("#0F1418"),
            BarTextColor = Colors.White,
        })
        {
            Title = "Benrify 試作",
        };
#if WINDOWS
        window.Width = 410;
        window.Height = 860;
#endif
        return window;
    }
}
