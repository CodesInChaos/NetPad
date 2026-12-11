namespace NetPad.Presentation;

public interface IDumpSink
{
    void ResultWrite<T>(T? o, DumpOptions? options = null);
    void SqlWrite<T>(T? o, DumpOptions? options = null);

    /// <summary>
    /// Writes a change to a <see cref="DumpContainer"/> that was already dumped. A sink that cannot change
    /// what it has already written writes the update's content as new output, which is what this does
    /// unless it is overridden.
    /// </summary>
    void ContainerWrite(DumpContainerUpdate update)
    {
        if (update.Mode == DumpContainerUpdateMode.Style)
        {
            return;
        }

        foreach (var item in update.Items)
        {
            ResultWrite(item);
        }
    }
}
