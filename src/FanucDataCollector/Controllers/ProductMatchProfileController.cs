using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Services.ProductMatch;
using Microsoft.AspNetCore.Mvc;

namespace FanucDataCollector.Controllers
{
    [ApiController]
    [Route("api/config/product-match-profiles")]
    [Produces("application/json")]
    public class ProductMatchProfileController : ControllerBase
    {
        private readonly IProductMatchService _match;

        public ProductMatchProfileController(IProductMatchService match)
        {
            _match = match;
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] bool? enable, CancellationToken ct)
        {
            var list = await _match.ListProfilesAsync(enable, ct);
            return Ok(ApiResponse<object>.Ok(list.Select(Map)));
        }

        [HttpGet("{id:long}")]
        public async Task<IActionResult> Get(long id, CancellationToken ct)
        {
            var p = await _match.GetProfileAsync(id, ct);
            if (p == null) return NotFound(ApiResponse.Fail("方案不存在", ErrorCodes.InvalidParameter));
            return Ok(ApiResponse<object>.Ok(Map(p)));
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] UpsertProductMatchProfileRequest req, CancellationToken ct)
        {
            try
            {
                var p = await _match.CreateProfileAsync(req, ct);
                return Ok(ApiResponse<object>.Ok(Map(p), "已创建"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UpsertProductMatchProfileRequest req, CancellationToken ct)
        {
            try
            {
                var p = await _match.UpdateProfileAsync(id, req, ct);
                return Ok(ApiResponse<object>.Ok(Map(p), "已更新"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Delete(long id, CancellationToken ct)
        {
            try
            {
                await _match.DeleteProfileAsync(id, ct);
                return Ok(ApiResponse.Ok("已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPost("{id:long}/rules")]
        public async Task<IActionResult> CreateRule(long id, [FromBody] UpsertProductMatchRuleRequest req, CancellationToken ct)
        {
            try
            {
                var r = await _match.UpsertRuleAsync(id, null, req, ct);
                return Ok(ApiResponse<object>.Ok(MapRule(r), "规则已添加"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpPut("{id:long}/rules/{ruleId:long}")]
        public async Task<IActionResult> UpdateRule(long id, long ruleId, [FromBody] UpsertProductMatchRuleRequest req, CancellationToken ct)
        {
            try
            {
                var r = await _match.UpsertRuleAsync(id, ruleId, req, ct);
                return Ok(ApiResponse<object>.Ok(MapRule(r), "规则已更新"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        [HttpDelete("rules/{ruleId:long}")]
        public async Task<IActionResult> DeleteRule(long ruleId, CancellationToken ct)
        {
            try
            {
                await _match.DeleteRuleAsync(ruleId, ct);
                return Ok(ApiResponse.Ok("规则已删除"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        /// <summary>试匹配：{ rawValue?, fields?, attributes? }</summary>
        [HttpPost("{id:long}/match")]
        public async Task<IActionResult> Match(long id, [FromBody] ProductMatchContext ctx, CancellationToken ct)
        {
            try
            {
                var result = await _match.MatchAsync(id, ctx ?? new ProductMatchContext(), ct);
                return Ok(ApiResponse<object>.Ok(new
                {
                    result.Success,
                    productId = result.Product?.Id,
                    productCode = result.Product?.ProductCode,
                    result.ProductTypeId,
                    result.MatchedByRule,
                    result.CandidateIds,
                    result.Message
                }, result.Message));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse.Fail(ex.Message, ErrorCodes.InvalidParameter));
            }
        }

        private static object Map(Data.Entities.ProductMatchProfile p) => new
        {
            p.Id,
            p.Name,
            p.Description,
            p.Enable,
            p.OnMulti,
            p.OnNotFound,
            p.CreatedAt,
            p.UpdatedAt,
            rules = (p.Rules ?? Array.Empty<Data.Entities.ProductMatchRule>()).Select(MapRule)
        };

        private static object MapRule(Data.Entities.ProductMatchRule r) => new
        {
            r.Id,
            r.ProfileId,
            r.SourceField,
            r.TargetField,
            r.Operator,
            r.Priority,
            r.Enable,
            r.CreatedAt
        };
    }
}
