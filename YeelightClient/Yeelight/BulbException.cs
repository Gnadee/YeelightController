namespace YeelightClient.Yeelight;

/// <summary>A command did not take effect. The message is written for the user.</summary>
internal sealed class BulbException(string message) : Exception(message);
