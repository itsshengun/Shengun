namespace Shengun.Core;

public static class Folders
{
    public static void Delete(string folder) => Retry(() =>
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    });

    public static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (attempt < 15 && e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(400);
            }
        }
    }
}
