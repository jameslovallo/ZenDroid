using ZenDroid.Services;

AssertDisplayArgument(1280, 720, 180, "--new-display=1280x720/180");
AssertDisplayArgument(1600, 900, 0, "--new-display=1600x900");
AssertDisplayArgument(0, 900, 180, "--new-display=/180");
AssertDisplayArgument(1600, 0, 180, "--new-display=/180");
AssertDisplayArgument(0, 0, 0, "--new-display");

Console.WriteLine("scrcpy launch display arguments passed.");

static void AssertDisplayArgument(int width, int height, int dpi, string expected)
{
    var actual = ScrcpyDisplayArguments.BuildNewDisplayArgument(width, height, dpi);
    if (actual != expected)
        throw new Exception($"Expected {expected}, got {actual}.");
}