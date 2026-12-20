# Document answer

An analyst's workspace: a filing and the questions asked of it.

## What is in here

- `.ethang/ui/Main.cs` - the panel. It reads `questions.md` and shows each answer with the
  file it came from; clicking a citation opens that file in the desktop's Files tab.
- `annual-report.pdf` - the document the answers cite.
- `questions.md` - the questions, the answers and the source each one came from.

## Opening it

```
dotnet run --project tools/eThangAgent.Demos -- materialize demos/document-answer %TEMP%\document-answer
ethang-agent %TEMP%\document-answer
```

## The screenshot the docs show

```
dotnet run --project tools/eThangAgent.Demos -- shot %TEMP%\document-answer site/public/images/use-cases/document-answer.png ui 435
```
