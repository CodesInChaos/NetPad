namespace NetPad.Presentation;

public interface IDumpSink
{
    void ResultWrite<T>(T? o, DumpOptions? options = null);
    void SqlWrite<T>(T? o, DumpOptions? options = null);

    /// <summary>
    /// Whether <see cref="ContainerWrite"/> changes what the container already shows. If so, an update
    /// that a later one makes pointless is not written when the later one is made before it is written.
    /// A sink that writes every update as new output gets every update.
    /// </summary>
    bool UpdatesContainersInPlace => false;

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
