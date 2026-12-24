// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

namespace CrossChannel;

/// <summary>
/// Sets the options of the CrossChannel source generator for the whole project. Most projects do not need it.
/// </summary>
/// <remarks>
/// Place it on any interface of the project. If several interfaces have it, only the first one found takes effect.
/// </remarks>
/// <example>
/// <code><![CDATA[
/// [CrossChannelGeneratorOptions(GenerateToFile = true)]
/// internal interface IGeneratorOptions
/// {
/// }
/// ]]></code>
/// </example>
[AttributeUsage(AttributeTargets.Interface, AllowMultiple = false, Inherited = true)]
public sealed class CrossChannelGeneratorOptionsAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CrossChannelGeneratorOptionsAttribute"/> class.
    /// </summary>
    public CrossChannelGeneratorOptionsAttribute()
    {
    }

    /// <summary>
    /// Gets or sets a value indicating whether to attach a debugger to the source generator. It is reserved and has no effect.
    /// </summary>
    public bool AttachDebugger { get; set; } = false;

    /// <summary>
    /// Gets or sets a value indicating whether the generated code is written to files instead of being added to the compilation. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// The files are written to the folder <c>Generated</c> beside the annotated source file. If the folder does not exist, the generated code is added to the compilation as usual.<br/>
    /// The files must be compiled as a part of the project, so the first build after a change does not contain them yet.
    /// To only look at the generated code, use the MSBuild property <c>EmitCompilerGeneratedFiles</c> instead.
    /// </remarks>
    public bool GenerateToFile { get; set; } = false;
}
