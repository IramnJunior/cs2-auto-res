namespace CS2AutoRes;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (ResolutionTest.IsWorker(args))
        {
            ResolutionTest.RunWorker(args);
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new Form1());
    }
}
