using FanucDataCollector.Controllers.Models;
using FanucDataCollector.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Controllers
{
    /// <summary>
    /// 可选模块开关查询（供前端菜单/路由过滤）。
    /// </summary>
    [ApiController]
    [Route("api/modules")]
    [Produces("application/json")]
    public class ModulesController : ControllerBase
    {
        private readonly ModulesOptions _options;

        public ModulesController(IOptions<ModulesOptions> options)
        {
            _options = options.Value;
        }

        /// <summary>
        /// GET /api/modules
        /// </summary>
        [HttpGet]
        [ProducesResponseType(typeof(ApiResponse<ModulesStatusDto>), 200)]
        public IActionResult GetModules()
        {
            var dto = new ModulesStatusDto
            {
                WriteDebug = _options.WriteDebug,
                BigScreen = _options.BigScreen,
                WorkOrder = _options.WorkOrder,
                Recipe = _options.Recipe,
                RecipeRequireDeviceScope = _options.RecipeRequireDeviceScope,
                Upstream = _options.Upstream
            };
            return Ok(ApiResponse<ModulesStatusDto>.Ok(dto));
        }
    }
}
