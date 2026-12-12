namespace DualLcd.Session;

public static class ShutdownSequence
{
    public static Exception? Run(Action joinRender, Action disposeHost, Action disposeModel)
    {
        joinRender();
        Exception? error = null;
        try
        {
            disposeHost();
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            disposeModel();
        }
        return error;
    }
}
