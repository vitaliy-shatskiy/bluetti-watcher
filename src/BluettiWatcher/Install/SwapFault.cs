namespace BluettiWatcher.Install;

/// <summary>How far a swap came before it failed.</summary>
internal enum SwapFault
{
    BeforeSwap,
    AfterSwap,
    NoHealthAnswer,
}
