using System;
using System.Collections.Generic;
using PdfViewer.UndoRedo;
using Xunit;

namespace PdfViewer.Tests
{
    /// <summary>
    /// Phase 1 纯逻辑单测：覆盖 Push/Undo/Redo、TryMerge、复合回滚、幂等、栈深、保存点 dirty。
    /// 不使用 WPF / Annotation，仅用 LambdaCommand + 假状态，验证引擎本身。
    /// </summary>
    public class UndoRedoTests
    {
        private readonly DictionaryEntityResolver _resolver = new();

        private sealed class Mutable { public int Value; }

        [Fact]
        public void Push_Undo_Redo_Restores_State()
        {
            var s = new Mutable(); s.Value = 1;   // 实时操作已完成
            var mgr = new UndoRedoManager();
            mgr.Push(new LambdaCommand("inc", r => s.Value++, r => s.Value--));
            Assert.Equal(1, s.Value);             // Push 不重复执行
            Assert.True(mgr.IsDirty);
            mgr.Undo();
            Assert.Equal(0, s.Value);
            mgr.Redo();
            Assert.Equal(1, s.Value);
        }

        [Fact]
        public void CanUndoRedo_And_StateChanged_Fires()
        {
            var mgr = new UndoRedoManager();
            int fired = 0; mgr.StateChanged += (_, _) => fired++;
            mgr.Push(new LambdaCommand("a", r => { }, r => { }));
            Assert.True(mgr.CanUndo); Assert.False(mgr.CanRedo);
            mgr.Undo();
            Assert.False(mgr.CanUndo); Assert.True(mgr.CanRedo);
            Assert.True(fired > 0);
        }

        [Fact]
        public void TryMerge_Merges_SameKey_Into_Single_Step()
        {
            var mgr = new UndoRedoManager();
            mgr.Push(new LambdaCommand("mv", r => { }, r => { }, mergeKey: "move:A"));
            mgr.Push(new LambdaCommand("mv", r => { }, r => { }, mergeKey: "move:A"));
            Assert.Equal(1, mgr.UndoCount);      // 合并为 1 条
        }

        [Fact]
        public void TryMerge_NoMerge_On_Different_Key()
        {
            var mgr = new UndoRedoManager();
            mgr.Push(new LambdaCommand("mv", r => { }, r => { }, mergeKey: "move:A"));
            mgr.Push(new LambdaCommand("mv", r => { }, r => { }, mergeKey: "move:B"));
            Assert.Equal(2, mgr.UndoCount);
        }

        [Fact]
        public void Composite_PartialFailure_RollsBack_Successful_Children()
        {
            var log = new List<string>();
            var a = new LambdaCommand("A", r => log.Add("A+"), r => log.Add("A-"));
            var b = new LambdaCommand("B", r => throw new InvalidOperationException("boom"), r => { });
            var comp = new CompositeCommand("tx", new[] { a, b });

            var ex = Assert.Throws<InvalidOperationException>(() => comp.Apply(_resolver));
            Assert.Equal("boom", ex.Message);
            Assert.Contains("A+", log);   // A 已执行
            Assert.Contains("A-", log);   // A 已回滚
        }

        [Fact]
        public void Composite_Undo_Reverses_Children_In_Order()
        {
            var log = new List<string>();
            var a = new LambdaCommand("A", r => log.Add("A+"), r => log.Add("A-"));
            var b = new LambdaCommand("B", r => log.Add("B+"), r => log.Add("B-"));
            var comp = new CompositeCommand("tx", new[] { a, b });
            comp.Apply(_resolver);
            log.Clear();
            comp.Undo(_resolver);
            Assert.Equal(new[] { "B-", "A-" }, log);   // 逆序撤销
        }

        [Fact]
        public void Idempotent_ApplyTwice_Noop()
        {
            var s = new Mutable();
            var cmd = new LambdaCommand("x", r => s.Value++, r => s.Value--);
            cmd.Apply(_resolver); Assert.Equal(1, s.Value);
            cmd.Apply(_resolver); Assert.Equal(1, s.Value);   // 幂等
            cmd.Undo(_resolver); Assert.Equal(0, s.Value);
            cmd.Undo(_resolver); Assert.Equal(0, s.Value);   // 幂等
        }

        [Fact]
        public void MaxDepth_Drops_Oldest()
        {
            var mgr = new UndoRedoManager { MaxDepth = 2 };
            mgr.Push(new LambdaCommand("a", r => { }, r => { }));
            mgr.Push(new LambdaCommand("b", r => { }, r => { }));
            mgr.Push(new LambdaCommand("c", r => { }, r => { }));
            Assert.Equal(2, mgr.UndoCount);             // 最旧 a 被丢弃
        }

        [Fact]
        public void OnlyTheSavedHistoryRevisionIsClean()
        {
            var mgr = new UndoRedoManager();
            mgr.Push(new LambdaCommand("a", r => { }, r => { }));
            Assert.True(mgr.IsDirty);
            mgr.MarkSavePoint();
            Assert.False(mgr.IsDirty);
            mgr.Undo();
            Assert.True(mgr.IsDirty);   // Undo leaves the saved revision.
            mgr.Redo();
            Assert.False(mgr.IsDirty);
            mgr.Push(new LambdaCommand("b", r => { }, r => { }));
            Assert.True(mgr.IsDirty);
            mgr.Undo();
            Assert.False(mgr.IsDirty);
        }

        [Fact]
        public void ViewCommand_DoesNot_Affect_Dirty()
        {
            var mgr = new UndoRedoManager();
            mgr.Push(new LambdaCommand("rotate-view", r => { }, r => { }, isView: true));
            Assert.False(mgr.IsDirty);
        }

        [Fact]
        public void Clear_Empties_Stacks_And_Dirty()
        {
            var mgr = new UndoRedoManager();
            mgr.Push(new LambdaCommand("a", r => { }, r => { }));
            mgr.Undo();
            mgr.Clear();
            Assert.False(mgr.CanUndo);
            Assert.False(mgr.CanRedo);
            Assert.False(mgr.IsDirty);
        }

        [Fact]
        public void ObjectCommand_Resolves_Via_Resolver()
        {
            var store = new DictionaryEntityResolver();
            var target = new Mutable();
            store.IndexAdd("nm1", target);
            var mgr = new UndoRedoManager(annoResolver: store);

            var cmd = new TestObjectCommand("nm1");
            mgr.Push(cmd);                 // 实时已改
            target.Value = 5;
            Assert.Equal(5, target.Value);
            mgr.Undo();
            Assert.Equal(0, target.Value); // 命令把对象恢复为 0
            mgr.Redo();
            Assert.Equal(5, target.Value);
        }

        /// <summary>测试用对象命令：Undo 置 0、Apply 置 5（验证 resolver 现场解析）。</summary>
        private sealed class TestObjectCommand : ObjectCommandBase
        {
            public TestObjectCommand(string nm) : base(EntityId.Annotation(nm)) { }
            public override string Description => "test-obj";
            protected override void DoApplyOn(object live) => ((Mutable)live).Value = 5;
            protected override void DoUndoOn(object live) => ((Mutable)live).Value = 0;
        }
    }
}
