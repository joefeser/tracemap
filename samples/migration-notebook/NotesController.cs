using Microsoft.AspNetCore.Mvc;

namespace MigrationNotebook;

[ApiController]
[Route("api/note")]
public sealed class NotesController(NoteStore store) : ControllerBase
{
    [HttpGet]
    public Note Read() => store.Read();

    [HttpPut]
    public IActionResult Save(Note note)
    {
        if (string.IsNullOrWhiteSpace(note.Text) || note.Text.Length > 200)
            return BadRequest("Enter between 1 and 200 characters.");
        store.Save(note);
        return Ok(store.Read());
    }
}

public sealed record Note(string Text);
