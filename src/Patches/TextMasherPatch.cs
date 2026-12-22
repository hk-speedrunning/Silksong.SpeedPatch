using System;
using System.Linq;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using SilksongDoorstop;
using UnityEngine;

namespace SilksongDoorstop.Patches;

internal class TextMasherPatch : Patch
{
    private ModuleDefinition _targetModule;
    private TypeDefinition _targetType;

    private int _delayMillis;

    public TextMasherPatch(ModuleDefinition targetModule, float rate)
    {
        _targetModule = targetModule;
        _targetType = _targetModule.GetType(nameof(DialogueBox));


        if (rate == 0) {
            _delayMillis = 0;
        } else {
            _delayMillis = (int)Math.Floor((1.0 / rate) * 1000.0);
        }
    }

    public void ApplyPatch()
    {
        FieldDefinition instantAdvanceLineWait = new("instantAdvanceLineWait", FieldAttributes.Private, _targetModule.TypeSystem.Boolean);
        FieldDefinition firstOpenDelayTimer = new("firstOpenDelayTimer", FieldAttributes.Private, _targetModule.TypeSystem.Single);
        FieldDefinition lineEndTimer = new("lineEndTimer", FieldAttributes.Private, _targetModule.TypeSystem.Single);
        FieldDefinition mashingStartTime = new("mashingStartTime", FieldAttributes.Private, _targetModule.ImportReference(typeof(DateTime)));
        FieldDefinition timeMailBox = new("timeMailBox", FieldAttributes.Private, _targetModule.TypeSystem.Single);
        FieldDefinition hasTextTimeMail = new("hasTextTimeMail", FieldAttributes.Private, _targetModule.TypeSystem.Boolean);

        _targetType.Fields.Add(instantAdvanceLineWait);
        _targetType.Fields.Add(firstOpenDelayTimer);
        _targetType.Fields.Add(lineEndTimer);
        _targetType.Fields.Add(mashingStartTime);
        _targetType.Fields.Add(timeMailBox);
        _targetType.Fields.Add(hasTextTimeMail);

        PatchRunDialogue(firstOpenDelayTimer, lineEndTimer);
        PatchLineEndedWait(instantAdvanceLineWait);
        PatchClose(firstOpenDelayTimer);
        MethodReference isMashButtonHeld =  AddIsMashButtonHeld();
        MethodReference getTimeSinceEarliestValidMash = AddGetTimeSinceEarliestValidMash(mashingStartTime);
        MethodReference emptyTimeMailBox = AddEmptyTimeMailBox(timeMailBox, hasTextTimeMail);
        MethodReference putValueInTimeMailBox = AddPutValueInTimeMailBox(timeMailBox, hasTextTimeMail);
        PatchPrintText(hasTextTimeMail, emptyTimeMailBox);
        PatchUpdate(instantAdvanceLineWait, firstOpenDelayTimer, lineEndTimer, mashingStartTime, isMashButtonHeld, getTimeSinceEarliestValidMash, emptyTimeMailBox, putValueInTimeMailBox);
    }

    private void PatchRunDialogue(FieldReference firstOpenDelayTimer, FieldReference lineEndTimer) 
    {
        FieldDefinition firstOpenDelay = _targetType.Fields.First(field => field.Name == "firstOpenDelay");
        FieldDefinition lineEndPause = _targetType.Fields.First(field => field.Name == "lineEndPause");

        TypeDefinition coroutineType = _targetType.NestedTypes.First(type => type.Name.StartsWith("<RunDialogue>d__"));
        MethodDefinition runDialogueMethod = coroutineType.Methods.First(method => method.Name == "MoveNext");

        TypeDefinition extensionsType = _targetModule.GetType(nameof(Extensions));

        using ILContext ilContext = new(runDialogueMethod);
        ILCursor il = new(ilContext);

        il.Goto(0);
        il.GotoNext(MoveType.After, i => i.MatchCall(extensionsType.Methods.First(method => method.Name == nameof(Extensions.SendEventSafe))));
        
        /*
         * textMesh.text = string.Empty;
         * hudFSM.SendEventSafe("OUT");
         * <-- BEGIN INJECTED -->
         * firstOpenDelayTimer = firstOpenDelay; 
         * <-- END INJECTED -->
         * yield return new WaitForSeconds(firstOpenDelay);
         */
        il.EmitLdloc(1);
        il.EmitLdloc(1);
        il.EmitLdfld(firstOpenDelay);
        il.EmitStfld(firstOpenDelayTimer);

        il.Goto(0);
        il.GotoNext(MoveType.Before, 
            i => i.MatchLdarg0(),
            i => i.MatchLdloc1(),
            i => i.MatchLdfld(lineEndPause),
            i => i.Match(OpCodes.Newobj)
        );

        /*
         * yield return new StartCoroutine(PrintText(textInfo, pageIndex));
         * <-- BEGIN INJECTED -->
         * lineEndTimer = lineEndPause; 
         * <-- END INJECTED -->
         * yield return new WaitForSeconds(lineEndPause);
         */
        il.EmitLdloc1();
        il.EmitLdloc1();
        il.EmitLdfld(lineEndPause);
        il.EmitStfld(lineEndTimer);
    }

    private void PatchLineEndedWait(FieldReference instantAdvanceLineWait)
    {
        TypeDefinition coroutineType = _targetType.NestedTypes.First(type => type.Name.StartsWith("<LineEndedWait>d__"));
        MethodDefinition lineEndedWaitMethod = coroutineType.Methods.First(method => method.Name == "MoveNext");

        using ILContext ilContext = new(lineEndedWaitMethod);
        ILCursor il = new(ilContext);

        il.Goto(0);
        il.GotoNext(MoveType.Before, 
            i => i.MatchLdloc1(),
            i => i.Match(OpCodes.Ldfld),
            i => i.Match(OpCodes.Brfalse_S),
            i => i.MatchLdloc1(),
            i => i.Match(OpCodes.Ldfld),
            i => i.Match(OpCodes.Brfalse_S)
        );

        il.Prev = il.Next!;

        /*
         * waitingToAdvance = true;
         * while (true)
         * {
         *     <-- BEGIN INJECTED -->
         *     if (instantAdvanceLineWait)
         *     {
         *         instantAdvanceLineWait = false;
         *         AdvanceConversation();
         *         break;
         *     }
         *     <-- END INJECTED -->
         *     if (!waitingToAdvance || conversationEnded)
         *     {
         *         break;
         *     }
         *     yield return null;
         * }
         */
        ILLabel noInstantAdvance = il.DefineLabel();
        ILLabel afterInstantAdvance = il.DefineLabel();

        il.EmitLdfld(instantAdvanceLineWait);
        il.EmitBrfalse(noInstantAdvance);

        il.MarkLabel(noInstantAdvance);
        il.MoveAfterLabels();
        il.EmitLdloc(1);

        il.Next = il.Prev;
        il.MoveBeforeLabels();
        il.EmitLdloc1();
        il.EmitLdcI4(0);
        il.EmitStfld(instantAdvanceLineWait);
        il.EmitLdloc1();
        il.EmitCall(_targetType.Methods.First(method => method.Name == "AdvanceConversation"));
        il.EmitBr(afterInstantAdvance);

        il.GotoNext(MoveType.After, 
            i => i.Match(OpCodes.Brfalse_S),
            i => i.MatchLdloc1(),
            i => i.Match(OpCodes.Ldfld),
            i => i.Match(OpCodes.Brfalse_S)
        );
        il.MarkLabel(afterInstantAdvance);

        FixILLabels(il);
    }

    private void PatchClose(FieldReference firstOpenDelayTimer)
    {
        TypeDefinition coroutineType = _targetType.NestedTypes.First(type => type.Name.StartsWith("<Close>d__"));
        MethodDefinition closeMethod = coroutineType.Methods.First(method => method.Name == "MoveNext");

        using ILContext ilContext = new(closeMethod);
        ILCursor il = new(ilContext);

        il.Goto(0);

        il.GotoNext(MoveType.After,
            i => i.MatchLdloc1(),
            i => i.Match(OpCodes.Ldfld),
            i => i.MatchLdcI4(0),
            i => i.Match(OpCodes.Callvirt),
            i => i.MatchStloc2()
        );

        /*
         * yeild return null;
         * AnimatorStateInfo currentAnimatorStateInfo = animator.getCurrentAnimatorStateInfo(0);
         * <-- BEGIN INJECTED -->
         * firstOpenDelayTimer = currentAnimatorStateInfo.length;
         * <-- END INJECTED -->
         * yield return new WaitForSeconds(currentAnimatorStateInfo.length);
         */
        il.EmitLdloc1();
        il.EmitLdloca(2);
        il.EmitCall(_targetModule.ImportReference(typeof(AnimatorStateInfo)
                    .GetProperty(nameof(AnimatorStateInfo.length))!.GetMethod));
        il.EmitStfld(firstOpenDelayTimer);
    }

    private MethodReference AddIsMashButtonHeld()
    {
        MethodDefinition isMashButtonHeld = new("IsMashButtonHeld", MethodAttributes.Private, _targetModule.TypeSystem.Boolean);
        _targetType.Methods.Add(isMashButtonHeld);

        MethodReference getIsPressed = _targetModule.GetType("InControl.OneAxisInputControl").Methods.First(method => method.Name == "get_IsPressed");
        TypeDefinition managerSingleton = _targetModule.GetType("ManagerSingleton`1");
        MethodDefinition getSingletonInstance = managerSingleton.Methods.First(method => method.Name == "get_Instance");

        GenericInstanceType inputHandlerSingleton = new(managerSingleton);
        inputHandlerSingleton.GenericArguments.Add(_targetModule.GetType(nameof(InputHandler)));
        MethodReference getInputHandlerInstance = new(getSingletonInstance.Name, getSingletonInstance.ReturnType, inputHandlerSingleton){
            HasThis = getSingletonInstance.HasThis,
            ExplicitThis = getSingletonInstance.ExplicitThis,
            CallingConvention = getSingletonInstance.CallingConvention
        };

        using ILContext ilContext = new(isMashButtonHeld);
        ILCursor il = new(ilContext);

        VariableDefinition heroActions = il.CreateLocal(_targetModule.GetType(nameof(HeroActions)));
        ILLabel returnTrue = il.DefineLabel();
        /*
         * InputHandler inputHandler = ManagerSingleton<InputHandler>.Instruction;
         * HeroActions heroActions = inputHandler.inputActions;
         * return Platform.Current.GetMenuAction(heroActions, false, true) != Platform.MenuActions.None
         *     || heroActions.Pause.IsPressed
         *     || heroActions.OpenInventory.IsPressed
         *     || heroActions.OpenInventoryMap.IsPressed
         *     || heroActions.OpenInventoryJournal.IsPressed
         *     || heroActions.OpenInventoryTools.IsPressed
         *     || heroActions.OpenInventoryQuests.IsPressed
         *     || heroActions.QuickCast.IsPressed
         *     || heroActions.SuperDash.IsPressed
         *     || heroActions.Dash.IsPressed
         *     || heroActions .QuickMap.IsPressed;
         */
        il.EmitCall(getInputHandlerInstance);
        il.EmitLdfld(_targetModule.GetType(nameof(InputHandler)).Fields.First(field => field.Name == nameof(InputHandler.inputActions)));
        il.EmitStloc(heroActions);

        il.EmitCall(_targetModule.GetType(nameof(Platform)).Methods.First(method => method.Name == "get_Current"));
        il.EmitLdloc(heroActions);
        il.EmitLdcI4(0);
        il.EmitLdcI4(1);
        il.EmitCallvirt(_targetModule.GetType(nameof(Platform)).Methods.First(method => method.Name == nameof(Platform.GetMenuAction) && method.Parameters.Count == 3));
        il.EmitBrtrue(returnTrue);

        il.EmitLdloc(heroActions);
        il.EmitLdfld(_targetModule.GetType(nameof(HeroActions)).Fields.First(field => field.Name == nameof(HeroActions.Pause)));
        il.EmitCallvirt(getIsPressed);
        il.EmitBrtrue(returnTrue);

        il.EmitLdloc(heroActions);
        il.EmitLdfld(_targetModule.GetType(nameof(HeroActions)).Fields.First(field => field.Name == nameof(HeroActions.OpenInventory)));
        il.EmitCallvirt(getIsPressed);
        il.EmitBrtrue(returnTrue);

        il.EmitLdloc(heroActions);
        il.EmitLdfld(_targetModule.GetType(nameof(HeroActions)).Fields.First(field => field.Name == nameof(HeroActions.OpenInventoryMap)));
        il.EmitCallvirt(getIsPressed);
        il.EmitBrtrue(returnTrue);

        il.EmitLdloc(heroActions);
        il.EmitLdfld(_targetModule.GetType(nameof(HeroActions)).Fields.First(field => field.Name == nameof(HeroActions.OpenInventoryJournal)));
        il.EmitCallvirt(getIsPressed);
        il.EmitBrtrue(returnTrue);

        il.EmitLdloc(heroActions);
        il.EmitLdfld(_targetModule.GetType(nameof(HeroActions)).Fields.First(field => field.Name == nameof(HeroActions.OpenInventoryTools)));
        il.EmitCallvirt(getIsPressed);
        il.EmitBrtrue(returnTrue);

        il.EmitLdloc(heroActions);
        il.EmitLdfld(_targetModule.GetType(nameof(HeroActions)).Fields.First(field => field.Name == nameof(HeroActions.OpenInventoryQuests)));
        il.EmitCallvirt(getIsPressed);
        il.EmitBrtrue(returnTrue);

        il.EmitLdloc(heroActions);
        il.EmitLdfld(_targetModule.GetType(nameof(HeroActions)).Fields.First(field => field.Name == nameof(HeroActions.QuickCast)));
        il.EmitCallvirt(getIsPressed);
        il.EmitBrtrue(returnTrue);

        il.EmitLdloc(heroActions);
        il.EmitLdfld(_targetModule.GetType(nameof(HeroActions)).Fields.First(field => field.Name == nameof(HeroActions.SuperDash)));
        il.EmitCallvirt(getIsPressed);
        il.EmitBrtrue(returnTrue);

        il.EmitLdloc(heroActions);
        il.EmitLdfld(_targetModule.GetType(nameof(HeroActions)).Fields.First(field => field.Name == nameof(HeroActions.Dash)));
        il.EmitCallvirt(getIsPressed);
        il.EmitBrtrue(returnTrue);

        il.EmitLdloc(heroActions);
        il.EmitLdfld(_targetModule.GetType(nameof(HeroActions)).Fields.First(field => field.Name == nameof(HeroActions.QuickMap)));
        il.EmitCallvirt(getIsPressed);
        il.EmitRet();

        il.MarkLabel(returnTrue);

        il.EmitLdcI4(1);
        il.EmitRet();

        FixILLabels(il);

        return isMashButtonHeld;
    }

    private MethodReference AddGetTimeSinceEarliestValidMash(FieldReference mashingStartTime)
    {
        MethodDefinition getTimeSinceEarliestValidMash = new("GetTimeSinceEarliestValidMash", MethodAttributes.Private, _targetModule.TypeSystem.Double);
        ParameterDefinition currentTime = new("currentTime", ParameterAttributes.None, _targetModule.ImportReference(typeof(DateTime)));
        ParameterDefinition millisecondsBetweenMashes = new("millisecondsBetweenMashes", ParameterAttributes.None, _targetModule.TypeSystem.Int32);
        ParameterDefinition millisecondsSinceValid = new("millisecondsSinceValid", ParameterAttributes.None, _targetModule.TypeSystem.Double);

        getTimeSinceEarliestValidMash.Parameters.Add(currentTime);
        getTimeSinceEarliestValidMash.Parameters.Add(millisecondsBetweenMashes);
        getTimeSinceEarliestValidMash.Parameters.Add(millisecondsSinceValid);

        _targetType.Methods.Add(getTimeSinceEarliestValidMash);

        using ILContext ilContext = new(getTimeSinceEarliestValidMash);
        ILCursor il = new(ilContext);

        il.Goto(0);

        /*
         * if (millisecondsBetweenMashes <= 0)
         * {
         *     return millisecondsSinceValid;
         * }
         */
        ILLabel possitveMilliseconds = il.DefineLabel();
        il.EmitLdarg(millisecondsBetweenMashes);
        il.EmitLdcI4(0);
        il.EmitBgt(possitveMilliseconds);
        il.EmitLdarg(millisecondsSinceValid);
        il.EmitRet();

        il.MarkLabel(possitveMilliseconds);

        VariableDefinition millisecondsFromStartToCurrent = il.CreateLocal(typeof(double));

        /*
         * millisecondsFromStartToCurrent = (currentFrameTime.Ticks - mashingStartTime.Ticks) / TimeSpan.TicksPerMillisecond;
         */
        il.EmitLdarga(currentTime);
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime) 
                    .GetProperty(nameof(DateTime.Ticks))!.GetMethod));
        il.EmitLdarg0();
        il.EmitLdflda(mashingStartTime);
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime) 
                    .GetProperty(nameof(DateTime.Ticks))!.GetMethod));
        il.EmitSub();
        il.EmitConvR8();
        il.EmitLdcR8(TimeSpan.TicksPerMillisecond);
        il.EmitConvR8();
        il.EmitDiv();
        il.EmitStloc(millisecondsFromStartToCurrent);

        /*
         * double validMashNumber = 1 + Math.Floor((millisecondsFromStartToCurrent - millisecondsSinceValid) / millisecondsBetweenMashes);
         * if (validMashNumber < 0)
         * {
         *     reutrn millisecondsFromStartToCurrent;
         * }
         */
        ILLabel postiveValidMashes = il.DefineLabel();
        il.EmitLdloc(millisecondsFromStartToCurrent);
        il.EmitDup();
        il.EmitLdarg(millisecondsSinceValid);
        il.EmitSub();
        il.EmitLdarg(millisecondsBetweenMashes);
        il.EmitConvR8();
        il.EmitDiv();
        il.EmitCall(_targetModule.ImportReference(typeof(Math)
                    .GetMethod(nameof(Math.Floor), new Type[] {typeof(double)})!));
        il.EmitLdcR8(1);
        il.EmitAdd();
        il.EmitDup();

        il.EmitLdcR8(0);
        il.EmitBge(postiveValidMashes);

        il.EmitPop();
        il.EmitPop();
        il.EmitLdloc(millisecondsFromStartToCurrent);
        il.EmitRet();

        il.MarkLabel(postiveValidMashes);

        il.EmitLdarg(millisecondsBetweenMashes);
        il.EmitConvR8();
        il.EmitMul();
        il.EmitSub();
        il.EmitRet();

        FixILLabels(il);

        return getTimeSinceEarliestValidMash;
    }

    private MethodReference AddEmptyTimeMailBox(FieldReference timeMailBox, FieldReference hasTextTimeMail)
    {
        MethodDefinition emptyTimeMailBox = new("EmptyTimeMailBox", MethodAttributes.Private, _targetModule.TypeSystem.Single);
        _targetType.Methods.Add(emptyTimeMailBox);

        using ILContext ilContext = new(emptyTimeMailBox);
        ILCursor il = new(ilContext);

        /*
         * float result = timeMailBox;
         * timeMailBox = 0;
         * hasTextTimeMail = false;
         * return result;
         */
        il.EmitLdarg0();
        il.EmitLdfld(timeMailBox);
        il.EmitLdarg0();
        il.EmitLdcR4(0);
        il.EmitStfld(timeMailBox);
        il.EmitLdarg0();
        il.EmitLdcI4(0);
        il.EmitStfld(hasTextTimeMail);
        il.EmitRet();

        return emptyTimeMailBox;
    }

    private MethodReference AddPutValueInTimeMailBox(FieldReference timeMailBox, FieldReference hasTextTimeMail)
    {
        MethodDefinition putValueInTimeMailBox = new("PutValueInTimeMailBox", MethodAttributes.Private, _targetModule.TypeSystem.Void);
        ParameterDefinition value = new("value", ParameterAttributes.None, _targetModule.TypeSystem.Single);

        putValueInTimeMailBox.Parameters.Add(value);

        _targetType.Methods.Add(putValueInTimeMailBox);

        using ILContext ilContext = new(putValueInTimeMailBox);
        ILCursor il = new(ilContext);

        /*
         * timeMailBox = value;
         * hasTextTimeMail = true;
         */
        il.EmitLdarg0();
        il.EmitLdarg(value);
        il.EmitStfld(timeMailBox);
        il.EmitLdarg0();
        il.EmitLdcI4(1);
        il.EmitStfld(hasTextTimeMail);
        il.EmitRet();

        return putValueInTimeMailBox;
    }

    private void PatchUpdate(FieldReference instantAdvanceLineWait, 
        FieldReference firstOpenDelayTimer, 
        FieldReference lineEndTimer, 
        FieldReference mashingStartTime, 
        MethodReference isMashButtonHeld, 
        MethodReference getTimeSinceEarliestValidMash,
        MethodReference emptyTimeMailBox,
        MethodReference putValueInTimeMailBox)
    {
        MethodDefinition update = _targetType.Methods.First(method => method.Name == "Update");

        FieldDefinition didFirstOpenDelayEndThisFrame = new("didFirstOpenDelayEndThisFrame", FieldAttributes.Private, _targetModule.TypeSystem.Boolean);
        FieldDefinition didLineEndTimerEndThisFrame = new("didLineEndTimerEndThisFrame", FieldAttributes.Private, _targetModule.TypeSystem.Boolean);
        FieldDefinition previousFrameTime = new("previousFrameTime", FieldAttributes.Private, _targetModule.ImportReference(typeof(DateTime)));

        _targetType.Fields.Add(didFirstOpenDelayEndThisFrame);
        _targetType.Fields.Add(didLineEndTimerEndThisFrame);
        _targetType.Fields.Add(previousFrameTime);

        using ILContext ilContext = new(update);
        ILCursor il = new(ilContext);

        il.Goto(0);
        il.RemoveRange(il.Instrs.Count);

        /*
         * if (didFirstOpenDelayEndThisFrame)
         * {
         *     didFirstOpenDelayEndThisFrame = false;      
         * }
         */
        ILLabel notDidFirstOpen = il.DefineLabel();
        il.EmitLdarg0();
        il.EmitLdfld(didFirstOpenDelayEndThisFrame);
        il.EmitBrfalse(notDidFirstOpen);

        il.EmitLdarg0();
        il.EmitLdcI4(0);
        il.EmitStfld(didFirstOpenDelayEndThisFrame);

        il.MarkLabel(notDidFirstOpen);

        /*
         * if (firstOpenDelayTimer > -1)
         * {
         *     firstOpenDelayTimer -= Time.deltaTime;
         *     if (firstOpenDelayTimer <= 0)
         *     {
         *         didFirstOpenDelayEndThisFrame = true;
         *     }
         * }
         */
        ILLabel notLtFirstOpen = il.DefineLabel();
        il.EmitLdarg0();
        il.EmitLdfld(firstOpenDelayTimer);
        il.EmitLdcR4(0);
        il.EmitBle(notLtFirstOpen);

        il.EmitLdarg0();
        il.EmitLdarg0();
        il.EmitLdfld(firstOpenDelayTimer);
        il.EmitCall(_targetModule.ImportReference(typeof(Time)
                    .GetProperty(nameof(Time.smoothDeltaTime))!.GetMethod));
        il.EmitSub();
        il.EmitStfld(firstOpenDelayTimer);
        il.EmitLdarg0();
        il.EmitLdfld(firstOpenDelayTimer);
        il.EmitLdcR4(0);
        il.EmitBlt(notLtFirstOpen);
        il.EmitLdarg0();
        il.EmitLdcI4(1);
        il.EmitStfld(didFirstOpenDelayEndThisFrame);

        il.MarkLabel(notLtFirstOpen);

        /*
         * if (didLineEndTimerEndThisFrame)
         * {
         *     didLineEndTimerEndThisFrame = false;      
         * }
         */
        ILLabel notDidLineEnd = il.DefineLabel();
        il.EmitLdarg0();
        il.EmitLdfld(didLineEndTimerEndThisFrame);
        il.EmitBrfalse(notDidLineEnd);

        il.EmitLdarg0();
        il.EmitLdcI4(0);
        il.EmitStfld(didLineEndTimerEndThisFrame);

        il.MarkLabel(notDidLineEnd);

        /*
         * if (lineEndTimer > -1)
         * {
         *     lineEndTimer -= Time.deltaTime;
         *     if (lineEndTimer <= 0)
         *     {
         *         didLineEndTimerEndThisFrame = true;
         *     }
         * }
         */
        ILLabel notLtLineEnd = il.DefineLabel();
        il.EmitLdarg0();
        il.EmitLdfld(lineEndTimer);
        il.EmitLdcR4(0);
        il.EmitBle(notLtLineEnd);

        il.EmitLdarg0();
        il.EmitLdarg0();
        il.EmitLdfld(lineEndTimer);
        il.EmitCall(_targetModule.ImportReference(typeof(Time)
                    .GetProperty(nameof(Time.smoothDeltaTime))!.GetMethod));
        il.EmitSub();
        il.EmitStfld(lineEndTimer);
        il.EmitLdarg0();
        il.EmitLdfld(lineEndTimer);
        il.EmitLdcR4(0);
        il.EmitBlt(notLtLineEnd);
        il.EmitLdarg0();
        il.EmitLdcI4(1);
        il.EmitStfld(didLineEndTimerEndThisFrame);

        il.MarkLabel(notLtLineEnd);

        FieldDefinition mashActive = new("mashActive", FieldAttributes.Private, _targetModule.TypeSystem.Boolean);

        _targetType.Fields.Add(mashActive);

        VariableDefinition currentFrameTime = il.CreateLocal(typeof(DateTime));

        /*
         * DateTime currentFrameTime = DateTime.Now;
         * if (mashActive)
         * {
         *     if (!IsMashButtonHeld())
         *     {
         *        mashingStartTime = default;
         *        mashActive = false;
         *     } else
         *     {
         *        AutoMashingUpdate(currentFrameTime);
         *     }
         * } else if (IsMashButtonHeld())
         * {
         *     mashingStartTime = currentFrameTime;
         *
         * }
         */
        ILLabel mashInActive = il.DefineLabel();
        ILLabel mashingUpdate = il.DefineLabel();
        ILLabel startMashing = il.DefineLabel();
        ILLabel end = il.DefineLabel();
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime)
                    .GetProperty(nameof(DateTime.Now))!.GetMethod));
        il.EmitStloc(currentFrameTime);
        il.EmitLdarg0();
        il.EmitCall(isMashButtonHeld);
        il.EmitLdarg0();
        il.EmitLdfld(mashActive);
        il.EmitBrfalse(mashInActive);
        il.EmitBrtrue(mashingUpdate);

        il.EmitLdarg0();
        il.EmitLdflda(mashingStartTime);
        il.EmitInitobj(typeof(DateTime));
        il.EmitLdarg0();
        il.EmitLdcI4(0);
        il.EmitStfld(mashActive);
        il.EmitBr(end);

        il.MarkLabel(mashInActive);

        il.EmitBrfalse(end);
        il.EmitLdarg0();
        il.EmitLdloc(currentFrameTime);
        il.EmitStfld(mashingStartTime);
        il.EmitLdarg0();
        il.EmitLdcI4(1);
        il.EmitStfld(mashActive);

        il.MarkLabel(end);

        il.EmitLdarg0();
        il.EmitLdloc(currentFrameTime);
        il.EmitStfld(previousFrameTime);
        il.EmitRet();

        il.MarkLabel(mashingUpdate);

        /*
         * double millisecondsFromStartToCurrent = (currentTime.Ticks - mashingStartTime.Ticks) / TimeSpan.TicksPerMillisecond;
         * double millisecondsFromStartToPrevious = (previousFrameTime.Ticks - mashingStartTime.Ticks) / (double)TimeSpan.TicksPerMillisecond;
         *
         * double timeBetweenPreviousFrameToNextMash = _delayMillis - millisecondsFromStartToPrevious % _delayMillis;
         * if (millisecondsFromStartToCurrent >= millisecondsFromStartToPrevious + timeBetweenPreviousFrameToNextMash)
         * {
         *     HandleMash(previousFrameTime, currentFrameTime, mashingStartTime, 0);
         * }
         */

        VariableDefinition millisecondsFromStartToPrevious = il.CreateLocal(typeof(double));

        il.EmitLdloca(currentFrameTime);
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime) 
                    .GetProperty(nameof(DateTime.Ticks))!.GetMethod));
        il.EmitLdarg0();
        il.EmitLdflda(mashingStartTime);
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime) 
                    .GetProperty(nameof(DateTime.Ticks))!.GetMethod));
        il.EmitSub();
        il.EmitConvR8();
        il.EmitLdcR8(TimeSpan.TicksPerMillisecond);
        il.EmitDiv();

        il.EmitLdarg0();
        il.EmitLdflda(previousFrameTime);
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime) 
                    .GetProperty(nameof(DateTime.Ticks))!.GetMethod));
        il.EmitLdarg0();
        il.EmitLdflda(mashingStartTime);
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime) 
                    .GetProperty(nameof(DateTime.Ticks))!.GetMethod));
        il.EmitSub();
        il.EmitConvR8();
        il.EmitLdcR8(TimeSpan.TicksPerMillisecond);
        il.EmitDiv();
        il.EmitStloc(millisecondsFromStartToPrevious);

        il.EmitLdloc(millisecondsFromStartToPrevious);

        il.EmitLdcI4(_delayMillis);
        il.EmitConvR8();
        il.EmitLdloc(millisecondsFromStartToPrevious);
        il.EmitLdcI4(_delayMillis);
        il.EmitConvR8();
        il.EmitRem();
        il.EmitSub();
        il.EmitConvR8();

        il.EmitAdd();

        il.EmitBlt(end);

        ILLabel handleTextSpeed = il.DefineLabel();
        ILLabel handleLineEnd = il.DefineLabel();

        /*
         * if (didFirstOpenDelayEndThisFrame || (isPrintingText && currentRevealSpeed == regularRevealSpeed))
         * {
         * // omitted
         * }
         */
        il.EmitLdarg0();
        il.EmitLdfld(didFirstOpenDelayEndThisFrame);
        il.EmitBrtrue(handleTextSpeed);

        il.EmitLdarg0();
        il.EmitLdfld(_targetType.Fields.First(field => field.Name == nameof(DialogueBox.isPrintingText)));
        il.EmitBrfalse(handleLineEnd);

        il.EmitLdarg0();
        il.EmitLdfld(_targetType.Fields.First(field => field.Name == nameof(DialogueBox.currentRevealSpeed)));
        il.EmitLdarg0();
        il.EmitLdfld(_targetType.Fields.First(field => field.Name == nameof(DialogueBox.regularRevealSpeed)));
        il.EmitBeq(handleTextSpeed);

        il.EmitBr(handleLineEnd);

        il.MarkLabel(handleTextSpeed);

        ILLabel setMillisAfterOpen = il.DefineLabel();
        ILLabel getTimeLabel = il.DefineLabel();
        VariableDefinition millisecondsSinceValidMash = il.CreateLocal(typeof(double));

        il.EmitLdarg0();
        il.EmitLdloc(currentFrameTime);
        il.EmitLdcI4(_delayMillis);

        /*
         * millisecondsSinceMashCanBeValid = didFirstOpenDelayEndThisFrame ? 
         *         -firstOpenDelay / Time.timeScale * TimeSpan.TicksPerSecond / TimeSpan.TicksPerMillisecond :
         *         (currentFrameTime.Ticks - previousFrameTime.Ticks) / TimeSpan.TicksPerMillisecond;
         */
        il.EmitLdarg0();
        il.EmitLdfld(didFirstOpenDelayEndThisFrame);
        il.EmitBrfalse(setMillisAfterOpen);

        il.EmitLdarg0();
        il.EmitLdfld(firstOpenDelayTimer);
        il.EmitNeg();
        il.EmitCall(_targetModule.ImportReference(typeof(Time)
                    .GetProperty(nameof(Time.timeScale))!.GetMethod));
        il.EmitDiv();
        il.EmitLdcR8(TimeSpan.TicksPerSecond / TimeSpan.TicksPerMillisecond);
        il.EmitMul();
        il.EmitBr(getTimeLabel);

        il.MarkLabel(setMillisAfterOpen);

        il.EmitLdloca(currentFrameTime);
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime) 
                    .GetProperty(nameof(DateTime.Ticks))!.GetMethod));
        il.EmitLdarg0();
        il.EmitLdflda(previousFrameTime);
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime) 
                    .GetProperty(nameof(DateTime.Ticks))!.GetMethod));
        il.EmitSub();
        il.EmitConvR8();
        il.EmitLdcR8(TimeSpan.TicksPerMillisecond);
        il.EmitConvR8();
        il.EmitDiv();

        il.MarkLabel(getTimeLabel);

        /*
         * double timeSinceEarliestValidMash = GetTimeSinceEarliestValidMash(currentTime, _delayMillis, millisecondsSinceMashCanBeValid);
         * if (timeSinceEarliestValidMash >= 0)
         * {
         *   // omitted
         * }
         */
        il.EmitCall(getTimeSinceEarliestValidMash);
        il.EmitStloc(millisecondsSinceValidMash);
        il.EmitLdloc(millisecondsSinceValidMash);
        il.EmitLdcR8(0);
        il.EmitBlt(handleLineEnd);

        /*
         * double scaledSecondsSinceValidMash = millisecondsSinceValidMash / TimeSpan.TicksPerMillisecond * Time.timeScale;
         * double characterCountToChangeBy = (fastRevealSpeed * scaledSecondsSinceValidMash + regularRevealSpeed * (Time.deltaTime - scaledSecondsSinceValidMash)) - fastRevealSpeed * Time.deltaTime;
         * PutValueInTimeMailBox(characterCountToChangeBy);
         * AdvanceConversation();
         */
        il.EmitLdarg0();
        VariableDefinition scaledSecondsSinceValidMash = il.CreateLocal(typeof(double));
        il.EmitLdloc(millisecondsSinceValidMash);
        il.EmitLdcR8(TimeSpan.TicksPerSecond / TimeSpan.TicksPerMillisecond);
        il.EmitDiv();
        il.EmitCall(_targetModule.ImportReference(typeof(Time)
                    .GetProperty(nameof(Time.timeScale))!.GetMethod));
        il.EmitMul();
        il.EmitStloc(scaledSecondsSinceValidMash);

        il.EmitLdarg0();
        il.EmitLdfld(_targetType.Fields.First(field => field.Name == nameof(DialogueBox.fastRevealSpeed)));
        il.EmitLdloc(scaledSecondsSinceValidMash);
        il.EmitMul();

        il.EmitCall(_targetModule.ImportReference(typeof(Time)
                    .GetProperty(nameof(Time.smoothDeltaTime))!.GetMethod));
        il.EmitLdloc(scaledSecondsSinceValidMash);
        il.EmitSub();
        il.EmitLdarg0();
        il.EmitLdfld(_targetType.Fields.First(field => field.Name == nameof(DialogueBox.regularRevealSpeed)));
        il.EmitMul();

        il.EmitAdd();

        il.EmitLdarg0();
        il.EmitLdfld(_targetType.Fields.First(field => field.Name == nameof(DialogueBox.fastRevealSpeed)));
        il.EmitCall(_targetModule.ImportReference(typeof(Time)
                    .GetProperty(nameof(Time.smoothDeltaTime))!.GetMethod));
        il.EmitMul();

        il.EmitSub();

        il.EmitCall(putValueInTimeMailBox);
        il.EmitLdarg0();
        il.EmitCall(_targetType.Methods.First(method => method.Name == "AdvanceConversation"));

        il.MarkLabel(handleLineEnd);

        /*
         * if (didLineEndTimerEndThisFrame)
         * {
         *     instantAdvanceLineWait = true;
         * }
         */
        ILLabel handleWaitingToAdvance = il.DefineLabel();
        il.EmitLdarg0();
        il.EmitLdfld(didLineEndTimerEndThisFrame);
        il.EmitBrfalse(handleWaitingToAdvance);

        il.EmitLdarg0();
        il.EmitLdcI4(1);
        il.EmitStfld(instantAdvanceLineWait);

        il.MarkLabel(handleWaitingToAdvance);

        /*
         * else if (waitingToAdvance)
         * {
         *     if (GetTimeSinceEarliestValidMash(currentFrameTime, _delayMillis, (currentFrameTime.Ticks - previousFrameTime.Ticks) / TimeSpan.TicksPerMillisecond) > 0)
         *     {
         *         instantAdvanceLineWait = true;
         *     }
         *     AdvanceConversation();
         * }
         */
        ILLabel timeSinceMashNotGt = il.DefineLabel();
        il.EmitLdarg0();
        il.EmitLdfld(_targetType.Fields.First(field => field.Name == nameof(DialogueBox.waitingToAdvance)));
        il.EmitBrfalse(end);

        il.EmitLdarg0();
        il.EmitLdloc(currentFrameTime);
        il.EmitLdcI4(_delayMillis);

        il.EmitLdloca(currentFrameTime);
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime) 
                    .GetProperty(nameof(DateTime.Ticks))!.GetMethod));
        il.EmitLdarg0();
        il.EmitLdflda(previousFrameTime);
        il.EmitCall(_targetModule.ImportReference(typeof(DateTime) 
                    .GetProperty(nameof(DateTime.Ticks))!.GetMethod));
        il.EmitSub();
        il.EmitConvR8();
        il.EmitLdcR8(TimeSpan.TicksPerMillisecond);
        il.EmitConvR8();
        il.EmitDiv();

        il.EmitCall(getTimeSinceEarliestValidMash);
        il.EmitLdcR8(0);
        il.EmitBle(timeSinceMashNotGt);

        il.EmitLdarg0();
        il.EmitLdcI4(1);
        il.EmitStfld(instantAdvanceLineWait);

        il.MarkLabel(timeSinceMashNotGt);

        il.EmitLdarg0();
        il.EmitCall(_targetType.Methods.First(method => method.Name == "AdvanceConversation"));

        il.EmitBr(end);

        FixILLabels(il);
    }

    private void PatchPrintText(FieldReference hasTextTimeMail, MethodReference emptyTimeMailBox)
    {
        TypeDefinition coroutineType = _targetType.NestedTypes.First(type => type.Name.StartsWith("<PrintText>d__"));
        MethodDefinition printTextMethod = coroutineType.Methods.First(method => method.Name == "MoveNext");

        FieldDefinition charactersSaved = new("charactersSaved", FieldAttributes.Private, _targetModule.TypeSystem.Single);
        FieldDefinition visibleCharaters = coroutineType.Fields.First(field => field.Name.StartsWith("<visibleCharacters>"));

        coroutineType.Fields.Add(charactersSaved);

        using ILContext ilContext = new(printTextMethod);
        ILCursor il = new(ilContext);

        List<Instruction> toReplace = new();

        // Short jump operands can overflow from adding extra instructions
        foreach (Instruction inst in il.Instrs)
        {
            if ((inst.OpCode.FlowControl == FlowControl.Cond_Branch || inst.OpCode.FlowControl == FlowControl.Branch) && inst.OpCode.OperandType == OperandType.ShortInlineBrTarget)
            {
                toReplace.Add(inst);
            }
        }

        foreach(Instruction inst in toReplace)
        {
            Instruction newInst;
            switch (inst.OpCode.Code)
            {
                case Code.Brtrue_S: 
                    newInst = il.IL.Create(OpCodes.Brtrue, (Instruction)inst.Operand);
                    break;
                case Code.Beq_S:
                    newInst = il.IL.Create(OpCodes.Beq, (Instruction)inst.Operand);
                    break;
                case Code.Blt_S:
                    newInst = il.IL.Create(OpCodes.Blt, (Instruction)inst.Operand);
                    break;
                default: 
                    continue;
            }

            il.IL.Replace(inst, newInst);
        }

        il.Goto(0);
        il.GotoNext(MoveType.After,
            i => i.MatchLdarg(0),
            i => i.MatchLdarg(0),
            i => i.Match(OpCodes.Ldflda),
            i => i.Match(OpCodes.Ldfld),
            i => i.MatchConvR4(),
            i => i.Match(OpCodes.Stfld)
        );

        /*
         * if (!CheatManager.IsTextPringSkipEnabled)
         * {
         * <-- BEGIN INJECTED -->
         *     float visibleCharacters = pageInfo.firstCharacterIndex;
         *     float charactersSaved = 0;
         *     if (hasTextTimeMail)
         *     {
         *         charactersSaved = EmptyTimeMailBox();
         *         visibleCharacters += charactersSaved;
         *     }
         * <-- END INJECTED -->
         * }
         */
        il.EmitLdarg0();
        il.EmitLdcR4(0);
        il.EmitStfld(charactersSaved);

        ILLabel noMail1 = il.DefineLabel();
        il.EmitLdloc1();
        il.EmitLdfld(hasTextTimeMail);
        il.EmitBrfalse(noMail1);
        il.EmitLdarg0();
        il.EmitLdloc1();
        il.EmitCall(emptyTimeMailBox);
        il.EmitStfld(charactersSaved);

        il.EmitLdarg0();
        il.EmitLdarg0();
        il.EmitLdfld(charactersSaved);
        il.EmitLdarg0();
        il.EmitLdfld(visibleCharaters);
        il.EmitAdd();
        il.EmitStfld(visibleCharaters);

        il.MarkLabel(noMail1);

        il.GotoNext(MoveType.Before, 
            i => i.MatchLdarg0(),
            i => i.MatchLdarg0(),
            i => i.Match(OpCodes.Ldfld),
            i => i.MatchLdloc1(),
            i => i.MatchLdfld(_targetType.Fields.First(field => field.Name == nameof(DialogueBox.currentRevealSpeed))),
            i => i.Match(OpCodes.Call)
        );

        /* yeild return null;
         * <-- BEGIN INJECTED -->
         * if (hasTextTimeMail)
         * {
         *     charactersSaved = EmptyTimeMailBox();
         *     visibleCharacters += charactersSaved;
         * }
         * <-- END INJECTED -->
         * visibleCharacters += currentRevealSpeed * Time.deltaTime;
         */
        
        ILLabel noMail2 = il.DefineLabel();
        il.EmitLdloc1();
        il.EmitLdfld(hasTextTimeMail);
        il.EmitBrfalse(noMail2);
        il.EmitLdarg0();
        il.EmitLdloc1();
        il.EmitCall(emptyTimeMailBox);
        il.EmitStfld(charactersSaved);

        il.EmitLdarg0();
        il.EmitLdarg0();
        il.EmitLdfld(charactersSaved);
        il.EmitLdarg0();
        il.EmitLdfld(visibleCharaters);
        il.EmitAdd();
        il.EmitStfld(visibleCharaters);

        il.MarkLabel(noMail2);

        FixILLabels(il);
    }

    private static void FixILLabels(ILCursor il)
    {
        // Cecil can't emit ILLabel operands correctly, it expects Instruction
        foreach (Instruction inst in il.Instrs)
        {
            if (inst.Operand is ILLabel label)
            {
                inst.Operand = label.Target!;
            }

            if (inst.Operand is ILLabel[] labels)
            {
                inst.Operand = labels.Select(x => x.Target).ToArray();
            }
        }
    }
}
