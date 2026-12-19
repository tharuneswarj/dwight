# Projects and memory (preview)

Projects group your files and chats. Memory keeps what Dwight learns about how you work, about you, and about each project, so a new chat does not start from nothing. Both are a preview in 1.1 and are off until you turn them on.

## Turn it on

In **Dwight > Settings...** turn on **Projects (preview)**. A short notice says what is saved and where. Memory is plain Markdown in `%APPDATA%\Dwight`: `user\workflow.md` (how you work), `user\user.md` (about you) and `projects\<id>\project.md` for each project.

## What goes to the model

Memory goes with each chat to whatever answers it: your provider with Run on: API key, or the app you run on with Claude Code or Codex. An app connected in MCP mode can read it too, through `dw_memory`. Dwight never saves keys, tokens or passwords, and it asks before it saves anything about clients, fees or other people.

## Projects

- The chip under the chat's text box shows the chat's project. Click it to move the chat, start a project or open **Manage projects**.
- The first chat on a file that is in no project offers a card: add it to the suggested project, start a new one, or choose **No project**.
- A project's page lists its files and its chats with no file. **New project chat** asks about the project with no file open.
- At the top of History, a card shows where you left off on this file. **Continue** opens its last chat.

## Seeing and changing memory

- When a turn saves something, a chip under it says where. **View** shows it; **Undo** takes it back.
- In Settings you can view, edit or clear each memory file.
- A project's page has a **Project memory** switch. Off, that project's file is neither read nor written.
- For one chat with nothing remembered, choose **New chat without memory** from the chip.
