using LogicControl.Core.Logic;

namespace LogicControl.App.ViewModels;

/// <summary>What is under the pointer on a drawn rung: an instruction, and the operand when it is on one.</summary>
public sealed record LadderTarget(Instruction? Instruction, string? Operand);
