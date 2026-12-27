namespace LogDetective.Application.Abstractions;

/// <summary>Folders with the user's data that the application can show.</summary>
public interface IDataLocations
{
    string DataDirectory { get; }

    string LogsDirectory { get; }
}
