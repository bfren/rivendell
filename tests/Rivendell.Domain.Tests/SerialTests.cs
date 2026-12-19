using Rivendell.Domain;

namespace Rivendell.Domain.Tests;

public class SerialTests
{
    private static readonly DateOnly Today = new(2026, 12, 19);

    [Fact]
    public void FirstOf_Returns_Date_With_00()
    {
        Assert.Equal(2026121900u, Serial.FirstOf(Today));
    }

    [Fact]
    public void Next_First_Change_Of_Day_Uses_Todays_First_Serial()
    {
        Assert.Equal(2026121900u, Serial.Next(2026121805u, Today));
    }

    [Fact]
    public void Next_Same_Day_Increments()
    {
        Assert.Equal(2026121902u, Serial.Next(2026121901u, Today));
    }

    [Fact]
    public void Next_After_99_Runs_Into_Next_Days_Range()
    {
        Assert.Equal(2026122000u, Serial.Next(2026121999u, Today));
    }

    [Fact]
    public void Next_Current_Ahead_Of_Today_Still_Increments()
    {
        Assert.Equal(2027010106u, Serial.Next(2027010105u, Today));
    }
}
