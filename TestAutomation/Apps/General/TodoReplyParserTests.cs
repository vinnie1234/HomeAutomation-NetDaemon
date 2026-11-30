using Automation.Helpers;
using FluentAssertions;
using Xunit;

namespace TestAutomation.Apps.General;

public class TodoReplyParserTests
{
    private static List<int> Numbers(string numbers) =>
        numbers.Length == 0 ? [] : numbers.Split(',').Select(int.Parse).ToList();

    // ---- one task open: "klaar", "ok" or a thumbs up is enough

    [Theory]
    [InlineData("klaar")]
    [InlineData("Klaar!")]
    [InlineData("Done")]
    [InlineData("done.")]
    [InlineData("gedaan")]
    [InlineData("Gedaan 👍")]
    [InlineData("Oke")]
    [InlineData("Oké")]
    [InlineData("ok")]
    [InlineData("okay")]
    [InlineData("yes")]
    [InlineData("ja")]
    [InlineData("top")]
    [InlineData("👍")]
    [InlineData("👍🏻")]
    [InlineData("👌")]
    [InlineData("✅")]
    [InlineData("✔️")]
    [InlineData("ik heb het gedaan")]
    [InlineData("dat is gelukt")]
    public void OneTaskOpen_AnAgreementTicksItOff(string text)
    {
        var reply = TodoReplyParser.Parse(text, itemCount: 1, openCount: 1);

        reply.Kind.Should().Be(TodoReplyKind.Done);
        reply.Numbers.Should().Equal(1);
    }

    [Theory]
    [InlineData("klaar", false)]
    [InlineData("done", false)]
    [InlineData("1", false)]
    [InlineData("alles gedaan", false)]
    [InlineData("ok", true)]
    [InlineData("Oke", true)]
    [InlineData("ja", true)]
    [InlineData("👍", true)]
    [InlineData("ja ja", true)]
    public void OnlyAShortAgreementIsWeak_BecauseItCanAnswerSomethingElse(string text, bool weak)
    {
        TodoReplyParser.Parse(text, itemCount: 3, openCount: 3).IsWeak.Should().Be(weak);
    }

    // ---- several tasks: which ones are done

    [Theory]
    [InlineData("1 en 3", 3, "1,3")]
    [InlineData("1,3", 3, "1,3")]
    [InlineData("1, 3", 3, "1,3")]
    [InlineData("1 3", 3, "1,3")]
    [InlineData("1 & 3", 3, "1,3")]
    [InlineData("1+3", 3, "1,3")]
    [InlineData("3 en 1", 3, "1,3")]
    [InlineData("nummer 1 en 3", 3, "1,3")]
    [InlineData("ik heb 1 en 3 gedaan", 3, "1,3")]
    [InlineData("1 en 3 gedaan", 3, "1,3")]
    [InlineData("1 en 3 zijn klaar", 3, "1,3")]
    [InlineData("1 t/m 3", 4, "1,2,3")]
    [InlineData("1-3", 4, "1,2,3")]
    [InlineData("1 tot 3", 4, "1,2,3")]
    [InlineData("2", 3, "2")]
    [InlineData("2 gedaan", 3, "2")]
    [InlineData("ja 2", 3, "2")]
    [InlineData("alles", 3, "1,2,3")]
    [InlineData("alles gedaan", 3, "1,2,3")]
    [InlineData("Alles klaar!", 3, "1,2,3")]
    [InlineData("allemaal", 3, "1,2,3")]
    [InlineData("allemaal gedaan 👍", 3, "1,2,3")]
    public void SeveralTasks_TheNumbersNamedAreDone(string text, int itemCount, string expected)
    {
        var reply = TodoReplyParser.Parse(text, itemCount, openCount: itemCount);

        reply.Kind.Should().Be(TodoReplyKind.Done);
        reply.Numbers.Should().Equal(Numbers(expected));
    }

    [Theory]
    [InlineData("alles behalve 2", 3, "1,3")]
    [InlineData("alles gedaan behalve 2", 3, "1,3")]
    [InlineData("allemaal behalve 2 en 3", 4, "1,4")]
    [InlineData("2 niet", 3, "1,3")]
    [InlineData("niet 2", 3, "1,3")]
    [InlineData("2 nog niet", 3, "1,3")]
    [InlineData("nog niet 2 en 4", 4, "1,3")]
    [InlineData("2 niet gedaan", 3, "1,3")]
    [InlineData("2 vergeten", 3, "1,3")]
    [InlineData("2 en 3 niet", 4, "1,4")]
    [InlineData("1 t/m 3 behalve 2", 3, "1,3")]
    public void SeveralTasks_TheNumbersNamedAsNotDoneLeaveTheOthersDone(string text, int itemCount, string expected)
    {
        var reply = TodoReplyParser.Parse(text, itemCount, openCount: itemCount);

        reply.Kind.Should().Be(TodoReplyKind.Done);
        reply.Numbers.Should().Equal(Numbers(expected));
    }

    [Theory]
    [InlineData("1 en 3 gedaan, 2 niet", 3, "1,3")]
    [InlineData("1 gedaan maar 2 niet", 3, "1")]
    [InlineData("1 en 2 gedaan, 3 nog niet", 3, "1,2")]
    public void BothInOneMessage_TheNumbersDoneWin(string text, int itemCount, string expected)
    {
        var reply = TodoReplyParser.Parse(text, itemCount, openCount: itemCount);

        reply.Kind.Should().Be(TodoReplyKind.Done);
        reply.Numbers.Should().Equal(Numbers(expected));
    }

    [Theory]
    [InlineData("nee")]
    [InlineData("nog niet")]
    [InlineData("niet")]
    [InlineData("niets")]
    [InlineData("later")]
    [InlineData("straks")]
    [InlineData("👎")]
    [InlineData("alles niet")]
    public void WithoutNumbers_ANoMeansNothingIsDone(string text)
    {
        var reply = TodoReplyParser.Parse(text, itemCount: 3, openCount: 3);

        reply.Kind.Should().Be(TodoReplyKind.NothingDone);
        reply.Numbers.Should().BeEmpty();
    }

    [Fact]
    public void AllNamedNotDone_AndNothingElse_MeansNothingIsDone()
    {
        TodoReplyParser.Parse("1 en 2 niet", itemCount: 2, openCount: 2).Kind.Should().Be(TodoReplyKind.NothingDone);
    }

    // ---- not clear: ask, do not guess

    [Theory]
    [InlineData("klaar")]
    [InlineData("gedaan")]
    [InlineData("ok")]
    [InlineData("👍")]
    [InlineData("ja")]
    public void SeveralTasksOpen_AnAgreementWithoutNumbersAsksWhichOnes(string text)
    {
        var reply = TodoReplyParser.Parse(text, itemCount: 3, openCount: 3);

        reply.Kind.Should().Be(TodoReplyKind.WhichOnes);
        reply.Numbers.Should().BeEmpty();
    }

    [Fact]
    public void WhenOnlyOneOfSeveralIsOpen_AnAgreementMeansThatOne()
    {
        // The numbers of the ones that were ticked off already are left out by the handler
        var reply = TodoReplyParser.Parse("klaar", itemCount: 3, openCount: 1);

        reply.Kind.Should().Be(TodoReplyKind.Done);
        reply.Numbers.Should().Equal(1, 2, 3);
    }

    [Theory]
    [InlineData("5", 3, "5")]
    [InlineData("0", 3, "0")]
    [InlineData("1 en 7", 3, "7")]
    [InlineData("alles behalve 4", 3, "4")]
    [InlineData("2 en 9 en 8", 3, "8,9")]
    [InlineData("4 gedaan", 1, "4")]
    public void ANumberThatIsNotInTheReminder_IsReported_AndNothingIsGuessed(string text, int itemCount, string unknown)
    {
        var reply = TodoReplyParser.Parse(text, itemCount, openCount: itemCount);

        reply.Kind.Should().Be(TodoReplyKind.UnknownNumber);
        reply.Numbers.Should().Equal(Numbers(unknown));
    }

    // ---- not a reply at all: a normal message goes on to the assistant

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Boodschappen melk")]
    [InlineData("hoe laat is het")]
    [InlineData("ik ben om 5 uur thuis")]
    [InlineData("klaar met werken")]
    [InlineData("1 liter melk")]
    [InlineData("zet het licht aan")]
    [InlineData("kun je 1 lamp aan zetten")]
    [InlineData("ja doe maar")]
    [InlineData("ok bedankt")]
    [InlineData("bel me om 3 uur")]
    [InlineData("0612345678")]
    [InlineData("1234")]
    [InlineData("wat staat er nog open?")]
    [InlineData("🎉")]
    [InlineData("nog")]
    public void ANormalMessage_IsNotAReply(string? text)
    {
        TodoReplyParser.Parse(text, itemCount: 3, openCount: 3).Kind.Should().Be(TodoReplyKind.NotAReply);
    }
}
