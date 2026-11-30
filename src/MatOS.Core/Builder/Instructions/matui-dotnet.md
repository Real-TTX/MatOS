
With MatUi, the Dockerfile copies the toolkit into the static folder before the publish:
`COPY matui/ src/App/wwwroot/matui/` between `COPY src/ src/` and `RUN dotnet publish …`, so the files are published with the app. The layout puts the sprite inline once: a small singleton service reads
`wwwroot/matui/matui-icons.svg` at the start (`IWebHostEnvironment.WebRootPath`) and the layout writes it with `@Html.Raw(...)` right after
the skip link. The toast of a save is `<div data-toast="@Model.StatusMessage" data-tone="success" hidden></div>` when there is one.
