using MediatR;

namespace NetPad.Plugins.OmniSharp.Features.CodeStructure;

public class GetCodeStructureQuery(Guid scriptId) : OmniSharpScriptQuery<CodeStructureResponse?>(scriptId)
{
    public class Handler(AppOmniSharpServer server) : IRequestHandler<GetCodeStructureQuery, CodeStructureResponse?>
    {
        public async Task<CodeStructureResponse?> Handle(GetCodeStructureQuery request, CancellationToken cancellationToken)
        {
            var response = await server.OmniSharpServer.SendAsync<CodeStructureResponse>(new OmniSharpCodeStructureRequest
            {
                FileName = server.Project.UserProgramFilePath
            }, cancellationToken);

            if (response?.Elements != null && server.LoadedCode != null)
            {
                MoveToEditor(response.Elements);
            }

            return response;
        }

        // A loaded file declares no types or members, but code of the script's can be on the line its statements
        // were put on
        private void MoveToEditor(IEnumerable<CodeStructureResponse.CodeElement> elements)
        {
            foreach (var element in elements)
            {
                foreach (var (name, range) in element.Ranges.ToArray())
                {
                    element.Ranges[name] = server.ToEditor(range);
                }

                MoveToEditor(element.Children);
            }
        }
    }
}
