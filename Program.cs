using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.CommandLine;
using YamlDotNet.Serialization;

namespace HeyRoslyn;

public record CodeOperation(string Type, string Target, string? Content = null, string? ClassName = null, string? MethodName = null);

public record OperationConfig(List<CodeOperation> Operations);

class Program
{
    static async Task<int> Main(string[] args)
    {
        var fileOption = new Option<string>(
            name: "--file",
            description: "C# file to modify")
        { IsRequired = true };

        var configOption = new Option<string?>(
            name: "--config",
            description: "YAML configuration file with operations");

        var operationOption = new Option<string?>(
            name: "--operation",
            description: "Single operation: delete-method, delete-class, insert-method, insert-class");

        var targetOption = new Option<string?>(
            name: "--target",
            description: "Target element name (class or method)");

        var contentOption = new Option<string?>(
            name: "--content",
            description: "Content to insert (for insert operations)");

        var classOption = new Option<string?>(
            name: "--class",
            description: "Class name (for method operations)");

        var rootCommand = new RootCommand("HeyRoslyn - C# code manipulation tool")
        {
            fileOption,
            configOption,
            operationOption,
            targetOption,
            contentOption,
            classOption
        };

        rootCommand.SetHandler(async (file, config, operation, target, content, className) =>
        {
            await ProcessFile(file, config, operation, target, content, className);
        }, fileOption, configOption, operationOption, targetOption, contentOption, classOption);

        return await rootCommand.InvokeAsync(args);
    }

    static async Task ProcessFile(string filePath, string? configPath, string? operation, string? target, string? content, string? className)
    {
        if (!File.Exists(filePath))
        {
            Console.Error.WriteLine($"File not found: {filePath}");
            return;
        }

        var sourceCode = await File.ReadAllTextAsync(filePath);
        var syntaxTree = CSharpSyntaxTree.ParseText(sourceCode);
        var root = syntaxTree.GetCompilationUnitRoot();

        var operations = new List<CodeOperation>();

        if (!string.IsNullOrEmpty(configPath))
        {
            operations.AddRange(LoadOperationsFromYaml(configPath));
        }
        else if (!string.IsNullOrEmpty(operation) && !string.IsNullOrEmpty(target))
        {
            operations.Add(new CodeOperation(operation, target, content, className));
        }
        else
        {
            Console.Error.WriteLine("Either --config or --operation and --target must be specified");
            return;
        }

        var modifiedRoot = root;
        foreach (var op in operations)
        {
            modifiedRoot = ApplyOperation(modifiedRoot, op);
        }

        var modifiedCode = modifiedRoot.NormalizeWhitespace().ToFullString();
        await File.WriteAllTextAsync(filePath, modifiedCode);
        Console.WriteLine($"Applied {operations.Count} operation(s) to {filePath}");
    }

    static List<CodeOperation> LoadOperationsFromYaml(string yamlPath)
    {
        if (!File.Exists(yamlPath))
        {
            Console.Error.WriteLine($"Config file not found: {yamlPath}");
            return new List<CodeOperation>();
        }

        try
        {
            var yaml = File.ReadAllText(yamlPath);
            var deserializer = new DeserializerBuilder().Build();
            
            // Parse as dynamic first to handle flexible YAML structure
            var yamlObject = deserializer.Deserialize(yaml) as Dictionary<object, object>;
            var operations = new List<CodeOperation>();
            
            if (yamlObject != null && yamlObject.ContainsKey("operations"))
            {
                var opsList = yamlObject["operations"] as List<object>;
                if (opsList != null)
                {
                    foreach (var opObj in opsList)
                    {
                        if (opObj is Dictionary<object, object> opDict)
                        {
                            var type = opDict.GetValueOrDefault("type")?.ToString() ?? "";
                            var target = opDict.GetValueOrDefault("target")?.ToString() ?? "";
                            var content = opDict.GetValueOrDefault("content")?.ToString();
                            var className = opDict.GetValueOrDefault("className")?.ToString();
                            
                            operations.Add(new CodeOperation(type, target, content, className));
                        }
                    }
                }
            }
            
            return operations;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error parsing YAML: {ex.Message}");
            return new List<CodeOperation>();
        }
    }

    static CompilationUnitSyntax ApplyOperation(CompilationUnitSyntax root, CodeOperation operation)
    {
        return operation.Type.ToLower() switch
        {
            "delete-class" => DeleteClass(root, operation.Target),
            "delete-method" => DeleteMethod(root, operation.Target, operation.ClassName),
            "insert-class" => InsertClass(root, operation.Content!),
            "insert-method" => InsertMethod(root, operation.Content!, operation.ClassName!),
            _ => throw new ArgumentException($"Unknown operation type: {operation.Type}")
        };
    }

    static CompilationUnitSyntax DeleteClass(CompilationUnitSyntax root, string className)
    {
        var classToRemove = root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => c.Identifier.ValueText == className);

        if (classToRemove != null)
        {
            return root.RemoveNode(classToRemove, SyntaxRemoveOptions.KeepNoTrivia)!;
        }

        Console.WriteLine($"Class '{className}' not found");
        return root;
    }

    static CompilationUnitSyntax DeleteMethod(CompilationUnitSyntax root, string methodName, string? className)
    {
        IEnumerable<MethodDeclarationSyntax> methods;

        if (!string.IsNullOrEmpty(className))
        {
            var targetClass = root.DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .FirstOrDefault(c => c.Identifier.ValueText == className);

            if (targetClass == null)
            {
                Console.WriteLine($"Class '{className}' not found");
                return root;
            }

            methods = targetClass.DescendantNodes().OfType<MethodDeclarationSyntax>();
        }
        else
        {
            methods = root.DescendantNodes().OfType<MethodDeclarationSyntax>();
        }

        var methodToRemove = methods.FirstOrDefault(m => m.Identifier.ValueText == methodName);

        if (methodToRemove != null)
        {
            return root.RemoveNode(methodToRemove, SyntaxRemoveOptions.KeepNoTrivia)!;
        }

        Console.WriteLine($"Method '{methodName}' not found");
        return root;
    }

    static CompilationUnitSyntax InsertClass(CompilationUnitSyntax root, string classContent)
    {
        var classDeclaration = SyntaxFactory.ParseMemberDeclaration(classContent) as ClassDeclarationSyntax;
        
        if (classDeclaration == null)
        {
            Console.Error.WriteLine("Invalid class content");
            return root;
        }

        return root.AddMembers(classDeclaration);
    }

    static CompilationUnitSyntax InsertMethod(CompilationUnitSyntax root, string methodContent, string className)
    {
        var targetClass = root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => c.Identifier.ValueText == className);

        if (targetClass == null)
        {
            Console.WriteLine($"Class '{className}' not found");
            return root;
        }

        var methodDeclaration = SyntaxFactory.ParseMemberDeclaration(methodContent) as MethodDeclarationSyntax;
        
        if (methodDeclaration == null)
        {
            Console.Error.WriteLine("Invalid method content");
            return root;
        }

        var updatedClass = targetClass.AddMembers(methodDeclaration);
        return root.ReplaceNode(targetClass, updatedClass);
    }
}