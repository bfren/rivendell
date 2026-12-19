using Microsoft.AspNetCore.Http.HttpResults;
using RazorSlices;

namespace Rivendell.Web.Tests;

public class RespondTests
{
    private static readonly Result<string> Failed =
        R.Fail("'{Name}' is not valid", "a_b");

    [Fact]
    public void Text_Shows_A_Failure_With_Its_Values()
    {
        // Act
        var result = Respond.Text(Failed, x => x);

        // Assert
        var content = Assert.IsType<ContentHttpResult>(result);
        Assert.Equal(400, content.StatusCode);
        Assert.Equal("'a_b' is not valid", content.ResponseContent);
    }

    [Fact]
    public void Page_Shows_A_Failure_With_Its_Values()
    {
        // Act
        var result = Respond.Page(Failed, _ => throw new InvalidOperationException("The view should not run"));

        // Assert
        var page = Assert.IsType<WithStatus>(result);
        var slice = Assert.IsAssignableFrom<RazorSlice<ErrorModel>>(page.Inner);
        Assert.Equal(400, page.Status);
        Assert.Equal(new ErrorModel(400, "'a_b' is not valid"), slice.Model);
    }
}
