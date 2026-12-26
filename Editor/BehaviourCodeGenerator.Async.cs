using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BetterUdon.Editor
{
    /// <summary>
    /// <c>async</c> and <c>await</c>. An <c>async</c> method becomes an enumerator, as in
    /// <c>BehaviourCodeGenerator.Enumerators.cs</c>, that gives the task of each <c>await</c> and at last the result.
    /// The C# in <see cref="TaskSource"/> goes on with it when that task has ended.
    /// </summary>
    internal sealed partial class BehaviourCodeGenerator
    {
        private const string TaskEvent = "__task";

        /// <summary>The <c>async</c> method that is being compiled, or null.</summary>
        private EnumeratorMethod _asyncMethod;

        /// <summary>Set just before the body of an <c>async</c> method is compiled, and not a call to it.</summary>
        private bool _compilesAsyncBody;

        private bool _waitsForTasks;
        private bool _hasTaskEvents;

        private static bool IsTaskType(ITypeSymbol type) =>
            type != null && TaskSource.FindReplacement(type.OriginalDefinition.ToDisplayString()) != null;

        /// <summary>The type of the value that a task gives, or null.</summary>
        private ITypeSymbol GetTaskResultType(ITypeSymbol task) =>
            task is INamedTypeSymbol { IsGenericType: true } type ? Substitute(type.TypeArguments[0]) : null;

        #region Methods

        /// <summary>Runs an <c>async</c> method, whose parameters are variables here, until it has to wait.</summary>
        private void EmitAsyncCall(IMethodSymbol method, ReturnContext returnContext, SyntaxNode node)
        {
            if (!method.ReturnsVoid && !IsTaskType(method.ReturnType) || IsIterator(method))
            {
                AddError($"'{method.Name}' has to return void, Task or Task<T> to be async.", node);
                return;
            }

            List<Slot> arguments = new List<Slot>();

            for (int i = 0; i < method.Parameters.Length; i++)
            {
                if (TryGetVariable(method.OriginalDefinition.Parameters[i], out LValue variable) || TryGetVariable(method.Parameters[i], out variable))
                    arguments.Add(variable.Get(true));
            }

            Slot code = CreateEnumerator(method, _thisSlot, arguments, node, out _);
            Slot task = CallTasks("Run", code);

            if (returnContext.ReturnSlot != null)
                Copy(task, returnContext.ReturnSlot);
        }

        private void EmitAsyncBody(EnumeratorMethod enumerator)
        {
            IMethodSymbol method = enumerator.Description.Method;
            ITypeSymbol resultType = method.ReturnsVoid ? null : GetTaskResultType(method.ReturnType);
            ReturnContext context = new ReturnContext
            {
                EndLabel = NewLabel("asyncEnd"),
                ReturnSlot = resultType == null ? null : NewSlot(resultType, "asyncResult"),
            };

            _asyncMethod = enumerator;
            _compilesAsyncBody = true;
            EmitMethodBody(method, context);
            _asyncMethod = null;
            _asm.MarkLabel(context.EndLabel);
            StoreStructField(_moveNext.ParameterSlots[0], EnumeratorCurrentIndex, context.ReturnSlot ?? ConstantSlot(_objectType, null));
        }

        private Slot EmitAwait(AwaitExpressionSyntax await)
        {
            ITypeSymbol type = GetType(await.Expression);
            ITypeSymbol resultType = GetTaskResultType(type);
            bool isConfigured = type?.Name == "ConfiguredTaskAwaitable" || type?.Name == "YieldAwaitable";

            if (_asyncMethod == null || !IsTaskType(type) && !isConfigured)
            {
                AddError($"'await' only works on a Task, not on '{type?.Name}'.", await);
                return NewSlot(GetType(await) ?? _objectType, "bad");
            }

            Slot value = EmitExpression(await.Expression);

            if (value == null)
                return null;

            Slot task = NewSlot(_objectType, "awaited");
            Copy(value, task);
            StoreStructField(_moveNext.ParameterSlots[0], EnumeratorCurrentIndex, task);
            EmitSuspend(_asyncMethod, "asyncResume", () => Copy(ConstantSlot(_boolType, true), _moveNext.ReturnSlot));
            return resultType == null ? null : ReadCompiledField(task, "Work", "Result", resultType);
        }

        #endregion

        #region Tasks

        private Slot CallTasks(string method, params Slot[] arguments)
        {
            INamedTypeSymbol type = _model.Compilation.GetTypeByMetadataName(CompiledNamespace + ".Works");
            return InlineMethod(type.GetMembers(method).OfType<IMethodSymbol>().Single(), null, arguments.ToList(), null);
        }

        /// <summary>Reads a field of a class in <see cref="TaskSource"/> as the type that it has in the user's code.</summary>
        private Slot ReadCompiledField(Slot instance, string className, string fieldName, ITypeSymbol type)
        {
            INamedTypeSymbol compiled = _model.Compilation.GetTypeByMetadataName(CompiledNamespace + "." + className);
            Slot value = NewSlot(type, "taskValue");
            PushObjectArrayIndex(instance, GetFieldIndex(compiled, compiled.GetMembers(fieldName).OfType<IFieldSymbol>().Single()), value);
            return MaybeCloneStruct(value);
        }

        private bool TryEmitTaskMethod(IMethodSymbol method, InvocationExpressionSyntax invocation, out Slot result)
        {
            result = null;

            if (!IsTaskType(method.ContainingType))
                return false;

            SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
            string name = method.ContainingType.Name + "." + method.Name;

            switch (name)
            {
                case "Task.Delay" when method.Parameters.Length == 1 && method.Parameters[0].Type.SpecialType == SpecialType.System_Int32:
                    _waitsForTasks = true;
                    result = Rebox(CallTasks("Delay", _udonThisSlot, ConvertTo(EmitExpression(arguments[0].Expression), _intType)), method.ReturnType);
                    return true;

                case "Task.Yield":
                    _waitsForTasks = true;
                    result = CallTasks("Yield", _udonThisSlot);
                    return true;

                case "Task.FromResult":
                    result = Rebox(CallTasks("From", EmitTaskResult(arguments[0].Expression, method.Parameters[0].Type)), method.ReturnType);
                    return true;

                case "Task.WhenAll":
                    Slot tasks = EmitTaskArray(method, invocation);
                    result = CallTasks("All", tasks);

                    if (method.IsGenericMethod)
                    {
                        INamedTypeSymbol works = _model.Compilation.GetTypeByMetadataName(CompiledNamespace + ".Works");
                        IMethodSymbol results = works.GetMembers("AllResults").OfType<IMethodSymbol>().Single();
                        result = InlineMethod(results.Construct(Substitute(method.TypeArguments[0])), null, new List<Slot> { result, tasks }, invocation);
                    }

                    result = Rebox(result, method.ReturnType);
                    return true;

                case "Task.WhenAny":
                    result = Rebox(CallTasks("Any", EmitTaskArray(method, invocation)), method.ReturnType);
                    return true;

                case "Task.ConfigureAwait":
                    result = EmitCallReceiver(invocation);
                    return true;

                case "TaskCompletionSource.SetResult":
                case "TaskCompletionSource.TrySetResult":
                    Slot source = EmitCallReceiver(invocation);
                    result = CallTasks(method.Name == "SetResult" ? "End" : "TryEnd", source,
                        EmitTaskResult(arguments[0].Expression, method.Parameters[0].Type));
                    return true;

                default:
                    AddError(DescribeTaskMember(name), invocation);
                    result = method.ReturnsVoid ? null : NewSlot(method.ReturnType, "bad");
                    return true;
            }
        }

        /// <summary>The value has to be of the exact type, because it is read as that type.</summary>
        private Slot EmitTaskResult(ExpressionSyntax expression, ITypeSymbol type)
        {
            type = Substitute(type);
            Slot value = ConvertTo(EmitCollectionArgument(expression, type), type);
            Slot result = NewSlot(_objectType, "taskResult");
            Copy(value, result);
            return result;
        }

        /// <summary>The argument of <c>WhenAll</c> and <c>WhenAny</c>: an array, a list, a query or several tasks.</summary>
        private Slot EmitTaskArray(IMethodSymbol method, InvocationExpressionSyntax invocation)
        {
            SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;

            if (arguments.Count == 1 && !IsTaskType(GetType(arguments[0].Expression)))
            {
                Slot value = EmitExpression(arguments[0].Expression);

                if (value?.Type is IArrayTypeSymbol)
                    return value;

                if (value != null && IsListType(value.Type, out ITypeSymbol elementType))
                    return EmitListToArray(value, elementType, invocation);

                AddError($"'Task.{method.Name}' needs an array or a List<T> here. Add .ToArray().", invocation);
            }

            int last = LastSideEffect(invocation.ArgumentList);
            List<Slot> tasks = arguments.Select((argument, i) => Hold(EmitExpression(argument.Expression), i < last)).ToList();
            ITypeSymbol taskType = method.IsGenericMethod
                ? Substitute(((INamedTypeSymbol)_model.Compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1")).Construct(method.TypeArguments[0]))
                : _model.Compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
            Slot array = NewSlot(_model.Compilation.CreateArrayTypeSymbol(taskType), "tasks");
            CreateObjectArray(array, tasks.Count);

            for (int i = 0; i < tasks.Count; i++)
                StoreStructField(array, i, tasks[i]);

            return array;
        }

        private bool TryEmitTaskProperty(IPropertySymbol property, Func<Slot> emitReceiver, SyntaxNode node, out Slot result)
        {
            result = null;

            if (!IsTaskType(property.ContainingType))
                return false;

            string name = property.ContainingType.Name + "." + property.Name;

            switch (name)
            {
                case "Task.CompletedTask":
                    result = Rebox(CallTasks("From", ConstantSlot(_objectType, null)), property.Type);
                    return true;

                case "Task.IsCompleted":
                case "Task.IsCompletedSuccessfully":
                    result = ReadCompiledField(emitReceiver(), "Work", "Done", _boolType);
                    return true;

                case "Task.Result":
                    Slot task = emitReceiver();
                    CallTasks("CheckDone", task);
                    result = ReadCompiledField(task, "Work", "Result", Substitute(property.Type));
                    return true;

                case "TaskCompletionSource.Task":
                    result = ReadCompiledField(emitReceiver(), "WorkSource", "Task", Substitute(property.Type));
                    return true;

                default:
                    AddError(DescribeTaskMember(name), node);
                    result = NewSlot(property.Type, "bad");
                    return true;
            }
        }

        private static string DescribeTaskMember(string name)
        {
            switch (name)
            {
                case "Task.Run":
                case "Task.Start":
                    return "Udon has no threads, so 'Task.Run' is not supported. Call the async method directly.";
                case "Task.Wait":
                case "Task.WaitAll":
                case "Task.WaitAny":
                case "Task.GetAwaiter":
                    return $"'{name}' would wait for ever, because Udon has one thread. Use await.";
                case "Task.ContinueWith":
                    return "'Task.ContinueWith' is not supported. Use await in an async method.";
                case "Task.Delay":
                    return "'Task.Delay' only works with a number of milliseconds.";
                default:
                    return $"'{name}' is not supported.";
            }
        }

        /// <summary>The events that <see cref="TaskSource"/> asks for. False when there is nothing to add.</summary>
        private bool EmitPendingTaskEvents()
        {
            if (!_waitsForTasks || _hasTaskEvents)
                return false;

            _hasTaskEvents = true;
            _asm.MarkEntryPoint(TaskEvent + "Time");
            CallTasks("TimeEnded");
            Halt();
            _asm.MarkEntryPoint(TaskEvent + "Frame");
            CallTasks("FrameEnded");
            Halt();
            return true;
        }

        #endregion
    }
}
