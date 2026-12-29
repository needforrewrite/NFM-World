using NFMWorld.DriverInterface.DriverInterface;

namespace NFMWorld;

public class FPSCounter
{
    private static double frames;
    private static double updates;
    private static double elapsed;
    private static double last;
    private static double now;
    private static readonly double msgFrequency = 0.05f;
    private static string msg;

    /// <summary>
    /// The msgFrequency here is the reporting time to update the message.
    /// </summary>
    public static void Update(GameTime gameTime, long tickUs, long frameMs, double asyncUs)
    {
        now = gameTime.TotalGameTime.TotalSeconds;
        elapsed = now - last;

        if (elapsed > msgFrequency)
        {
            msg =
                $"Fps: {frames / elapsed:0.00}\nElapsed time: {elapsed:0.00}\nTick: {tickUs}us\nGTC: {asyncUs:0.00}us\nFrame (CPU): {frameMs}ms\nUpdates: {updates}\nFrames: {frames}";
            //Console.WriteLine(msg);
            elapsed = 0;
            frames = 0;
            updates = 0;
            last = now;
        }

        updates++;
    }

    public static void Render()
    {
        G.SetFont(new Font(FontFamily.NotoSans, FontStyle.Plain, 16));
        G.SetColor(Color.White);
        G.DrawStringOutlined(msg, 10, 25, Color.Black, 1f);
        frames++;
    }
}
