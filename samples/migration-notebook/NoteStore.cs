namespace MigrationNotebook;

// Deliberately volatile baseline: restarting loses the saved note.
public sealed class NoteStore
{
    private Note note = new("Public fixture: edit this note.");
    public Note Read() => note;
    public void Save(Note value) => note = value;
}
