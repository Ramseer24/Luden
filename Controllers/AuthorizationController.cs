using Application.Abstractions.Interfaces;
using Application.Abstractions.Interfaces.Services;
using Application.DTOs.UserDTOs;
using Entities.Models;
using Microsoft.AspNetCore.Mvc;

namespace LudenWebAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class AuthorizationController(ITokenService _tokenService, IAuthorizationService _authorizationService, IUserService userService) : ControllerBase
    {
        [HttpPost("register")]
        public async Task<IActionResult> Register(UserRegisterDTO registerData)
        {
            if (string.IsNullOrEmpty(registerData.googleJwtToken))
            {
                if (string.IsNullOrWhiteSpace(registerData.Email) || string.IsNullOrWhiteSpace(registerData.Password) || registerData.Password.Length < 8)
                    return BadRequest("Email and a password of at least 8 characters are required.");
                registerData.Email = registerData.Email.Trim();
            }
            var result = await _authorizationService.RegisterAsync(registerData);

            if (result != RegisterStatus.Success)
            {
                return BadRequest(result.ToString());
            }
            return Ok(result.ToString());
        }

        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] UserLoginDTO loginData)
        {
            if (string.IsNullOrEmpty(loginData.googleJwtToken))
            {
                if (string.IsNullOrWhiteSpace(loginData.Email) || string.IsNullOrWhiteSpace(loginData.Password))
                    return BadRequest("Email and password are required.");
                loginData.Email = loginData.Email.Trim();
            }
            var result = await _authorizationService.LoginUserAsync(loginData);
            if (result != LoginStatus.Success)
            {
                return BadRequest(result.ToString());
            }
            //User? user;
            //if (!string.IsNullOrEmpty(loginData.googleJwtToken))
            //    user = await userService.GetByGoogleIdAsync(loginData.googleJwtToken);
            //else
            //    user = await userService.GetUserByEmailAsync(loginData.Email);
            var token = await _tokenService.GenerateToken(loginData);

            return Ok(new { token });
        }
    }
}
